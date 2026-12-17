using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>A newer version that may replace an installed one without changing its release line.</summary> */
public sealed record ComponentUpdate(string Component, string Name, string Installed, string Available)
{
    /** <summary>Sites and services that will use the newer version, separated by commas.</summary> */
    public string Users { get; init; } = "";
}

/** <summary>A published release of this program that is newer than the running one.</summary> */
public sealed record ProgramUpdate(string Version, Uri Url, string Sha256, string Notes);

/** <summary>Result of the last check, kept on disk so that opening the window does not repeat it.</summary> */
public sealed record UpdateReport(DateTime Checked, List<ComponentUpdate> Components, ProgramUpdate? Program, List<string> Failures)
{
    /** <summary>The program is checked more often than components, because that takes a single request.</summary> */
    public DateTime ProgramChecked { get; init; }

    /** <summary>Reason why the program could not be checked, or an empty text.</summary> */
    public string ProgramFailure { get; init; } = "";
}

/** <summary>Finds and installs newer versions of downloaded components and of the program itself.</summary> */
public sealed class Updates(Home home, string commandLineTool)
{
    private const string Releases = "https://api.github.com/repos/Beziworld/vhostel/releases?per_page=10";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan ProgramInterval = TimeSpan.FromHours(1);

    private readonly RuntimeStore _store = new(home);

    private string ReportFile => Path.Combine(home.Run, "updates.json");

    /**
     * <summary>Returns the stored result while it is fresh; entries installed in the meantime are left out.</summary>
     * <param name="force">Asks for everything again.</param>
     * <param name="program">Asks for the program again, without components.</param>
     */
    public async Task<UpdateReport> CheckAsync(bool force, bool program = false)
    {
        var report = force ? null : ReadReport();
        if (report is null || DateTime.UtcNow - report.Checked > CheckInterval)
        {
            report = await DownloadReportAsync();
            program = true;
        }

        if (program || DateTime.UtcNow - report.ProgramChecked > ProgramInterval)
        {
            report = await CheckProgramAsync(report);
            File.WriteAllText(ReportFile, JsonSerializer.Serialize(report));
        }

        var installed = _store.List().Select(runtime => (runtime.Id, runtime.Version)).Concat(Composer.Installed(home).Select(tool => (Composer.Id, tool.Version))).ToHashSet();
        return report with
        {
            Components = [.. report.Components.Where(item => installed.Contains((item.Component, item.Installed)) && !installed.Contains((item.Component, item.Available))).Select(item => ForUsers(item, Choices(item.Component))).OfType<ComponentUpdate>()],
            Program = report.Program is { } release && IsNewer(release.Version, Current) ? release : null,
        };
    }

    /** <summary>Versions chosen by sites and services for a component.</summary> */
    private List<(string Name, string Version)> Choices(string component)
    {
        var standard = home.LoadSettings().Php;
        return component switch
        {
            "php" => [.. home.LoadSites().Where(site => !site.UsesProxy).Select(site => (site.Domain, site.Php == "" ? standard : site.Php))],
            "node" or "python" => new Operations(home).ToolUsers(component),
            _ => [.. home.LoadServices().Where(service => service.Component == component).Select(service => (service.Name, DataFiles.Specification(home, home.LoadRecipes()[component], service)))],
        };
    }

    /** <summary>Adds the users of an update; null when everything that uses the old version is bound to its exact number.</summary> */
    public static ComponentUpdate? ForUsers(ComponentUpdate update, IReadOnlyCollection<(string Name, string Version)> choices)
    {
        var current = choices.Where(choice => RuntimeStore.Matches(update.Installed, choice.Version)).ToList();
        var following = current.Where(choice => RuntimeStore.Matches(update.Available, choice.Version)).Select(choice => choice.Name).ToList();
        return current.Count > 0 && following.Count == 0 ? null : update with { Users = string.Join(", ", following) };
    }

    /**
     * <summary>
     * Installs the newer version next to the old one. Sites and services follow a release line, so they switch on their own;
     * the old version is removed afterwards unless something is bound to its exact number.
     * </summary>
     * <returns>Warnings that do not invalidate the update.</returns>
     */
    public async Task<List<string>> ApplyAsync(ComponentUpdate update, Action<string> log, Action<int>? progress = null)
    {
        if (update.Component == Composer.Id)
        {
            var tool = Composer.Installed(home).Find(item => item.Version == update.Installed) ?? throw new VhostelException("Ta wersja nie jest już zainstalowana.");
            await Composer.InstallAsync(home, tool.Line, update.Available);
            return [];
        }

        var recipe = home.LoadRecipes().GetValueOrDefault(update.Component) is { BuiltIn: true } known ? known : throw new VhostelException($"Nieznany składnik {update.Component}.");
        var old = _store.List(recipe.Id).Find(runtime => !runtime.IsLinked && runtime.Version == update.Installed)
            ?? throw new VhostelException("Ta wersja nie jest już zainstalowana.");
        var operations = new Operations(home);
        await BackUpDatabasesAsync(recipe, old, log);
        await operations.InstallAsync(recipe, update.Available, log, progress);
        var warnings = new List<string>();
        if (await ControlPipe.RequestAsync(home, "reload") is { } response && response.StartsWith(ControlPipe.Warning, StringComparison.Ordinal))
        {
            warnings.Add(response[ControlPipe.Warning.Length..]);
        }

        // A replaced process finishes its requests before its files can be deleted.
        const int attempts = 8;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                operations.Uninstall(old);
                return warnings;
            }
            catch (VhostelException exception)
            {
                if (attempt == attempts || exception.InnerException is null)
                {
                    warnings.Add(Tr($"Poprzednia wersja {old.Version} pozostała na dysku: {exception.Message}"));
                    return warnings;
                }

                await Task.Delay(1000);
            }
        }
    }

    /** <summary>A newer server may convert its data files, after which the old version can no longer read them.</summary> */
    private async Task BackUpDatabasesAsync(Recipe recipe, Runtime old, Action<string> log)
    {
        if (recipe.Service?.Scheme is not ("mysql" or "postgres"))
        {
            return;
        }

        foreach (var endpoint in Services.Endpoints(home).Where(item => item.Component == recipe.Id && item.Version == old.Version && Ports.IsListening(item.Address, item.Port)))
        {
            foreach (var database in await Databases.ListAsync(home, endpoint))
            {
                log(Tr($"Kopia bazy {database.Name} przed aktualizacją."));
                await Backups.CreateAsync(home, endpoint, database.Name, true);
            }
        }
    }

    /**
     * <summary>
     * Downloads the newest installer, verifies it and starts it. The installer asks for consent and keeps the data directory.
     * The release is read from GitHub again, and the file goes to the private directory of the user, because the data directory
     * may be writable for other accounts of this computer.
     * </summary>
     */
    public async Task InstallProgramAsync(Action<string> log, Action<int>? progress = null)
    {
        var update = ParseProgram(await RuntimeStore.GetTextAsync(new Uri(Releases)), Current) ?? throw new VhostelException("Masz najnowszą wersję Vhostela.");
        var file = Path.Combine(Directory.CreateTempSubdirectory("vhostel-").FullName, $"Vhostel-{update.Version}-x64-setup.exe");
        await RuntimeStore.DownloadAsync(new Offer(update.Version, update.Url, update.Sha256), file, log, progress);
        await Supervisor.StopAsync(home);
        try
        {
            Process.Start(new ProcessStartInfo(file, $"/SP- /DIR=\"{Path.GetDirectoryName(commandLineTool)}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new VhostelException("Instalator nie został uruchomiony, bo nie udzielono zgody administratora.", exception);
        }
    }

    public static string Current => typeof(Updates).Assembly.GetName().Version!.ToString(3);

    public static bool IsNewer(string candidate, string current) => RuntimeStore.ParseVersion(candidate) > RuntimeStore.ParseVersion(current);

    /**
     * <summary>
     * Newest published release whose installer has a digest; without one the file could not be verified.
     * A release that needs an intermediate version says so in its notes with a line "Requires: x.y.z";
     * older installations are then offered the newest release they can move to.
     * </summary>
     */
    public static ProgramUpdate? ParseProgram(string json, string current)
    {
        using var document = JsonDocument.Parse(json);
        var notes = document.RootElement.EnumerateArray().ToDictionary(
            item => item.GetProperty("tag_name").GetString()!.TrimStart('v'),
            item => item.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "");
        return RuntimeStore.ParseGitHubReleases(json, @"^Vhostel-[\d.]+-x64-setup\.exe$")
            .Where(item => item.Sha256 is not null && IsNewer(item.Version, current) && !IsNewer(Required(notes[item.Version]), current))
            .OrderByDescending(item => RuntimeStore.ParseVersion(item.Version))
            .Select(item => new ProgramUpdate(item.Version, item.Url, item.Sha256!, notes[item.Version])).FirstOrDefault();
    }

    private static string Required(string notes) =>
        Regex.Match(notes, @"^Requires:\s*(\d+\.\d+\.\d+)\s*$", RegexOptions.Multiline) is { Success: true } match ? match.Groups[1].Value : "0.0.0";

    /** <summary>Pairs the newest installed version of every line with the newest offered one.</summary> */
    public static List<ComponentUpdate> Compare(Recipe recipe, IEnumerable<string> installed, IReadOnlyCollection<string> offered)
    {
        // Other components have a single current version, so a new line simply replaces the previous one.
        var keepsLine = recipe.Id is "php" or "node" or "python" || recipe.Service?.PerLine == true;
        return [.. installed.GroupBy(version => keepsLine ? recipe.Line(version) : "").Select(line =>
        {
            var current = line.MaxBy(RuntimeStore.ParseVersion)!;
            var newest = offered.Where(version => !keepsLine || recipe.Line(version) == line.Key).MaxBy(RuntimeStore.ParseVersion);
            return newest is not null && IsNewer(newest, current) ? new ComponentUpdate(recipe.Id, recipe.Name, current, newest) : null;
        }).OfType<ComponentUpdate>()];
    }

    private UpdateReport? ReadReport()
    {
        try
        {
            return File.Exists(ReportFile) ? JsonSerializer.Deserialize<UpdateReport>(File.ReadAllText(ReportFile)) : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return null;
        }
    }

    private async Task<UpdateReport> DownloadReportAsync()
    {
        var failures = new List<string>();
        var recipes = home.LoadRecipes();
        var installed = _store.List().Where(runtime => !runtime.IsLinked).GroupBy(runtime => runtime.Id)
            .Where(group => recipes.GetValueOrDefault(group.Key) is { BuiltIn: true, Sources.Count: > 0 });
        var found = await Task.WhenAll(installed.Select(async group =>
        {
            try
            {
                var recipe = recipes[group.Key];
                return Compare(recipe, group.Select(runtime => runtime.Version), [.. (await _store.AvailableAsync(recipe)).Select(offer => offer.Version)]);
            }
            catch (Exception exception) when (IsTemporary(exception))
            {
                lock (failures)
                {
                    failures.Add($"{group.Key}: {exception.Message}");
                }

                return [];
            }
        }));
        var composer = new List<ComponentUpdate>();
        try
        {
            if (Composer.Installed(home) is { Count: > 0 } tools)
            {
                var versions = await Composer.AvailableAsync();
                composer.AddRange(tools.Where(tool => IsNewer(versions[tool.Line], tool.Version)).Select(tool => new ComponentUpdate(Composer.Id, "Composer", tool.Version, versions[tool.Line])));
            }
        }
        catch (Exception exception) when (IsTemporary(exception))
        {
            failures.Add($"Composer: {exception.Message}");
        }

        return new UpdateReport(DateTime.UtcNow, [.. found.SelectMany(items => items), .. composer], null, failures);
    }

    /** <summary>A failed check keeps the release found earlier.</summary> */
    private static async Task<UpdateReport> CheckProgramAsync(UpdateReport report)
    {
        try
        {
            return report with { Program = ParseProgram(await RuntimeStore.GetTextAsync(new Uri(Releases)), Current), ProgramChecked = DateTime.UtcNow, ProgramFailure = "" };
        }
        catch (Exception exception) when (IsTemporary(exception))
        {
            return report with { ProgramChecked = DateTime.UtcNow, ProgramFailure = exception.Message };
        }
    }

    private static bool IsTemporary(Exception exception) => exception is VhostelException or JsonException or OperationCanceledException or KeyNotFoundException or InvalidOperationException;
}
