using System.Net;

namespace Vhostel.Core;

/** <summary>A newer release line and the lines visited on the way to it, ending with the line itself.</summary> */
public sealed record UpgradePath(string Line, List<string> Steps);

/** <summary>Result of an upgrade. Failure is empty when the requested line was reached.</summary> */
public sealed record UpgradeResult(string Reached, List<string> Completed, string Failure, List<string> Notes);

/**
 * <summary>
 * Moves a site or a database server to a newer release line in verified steps. A step that fails is undone,
 * so the last working version stays in use.
 * </summary>
 */
public sealed class Upgrades(Home home, string commandLineTool, Action<string> log, Action<int>? progress = null)
{
    /** <summary>Vendor that supports moving data to the directly following line only.</summary> */
    private const string StepwiseServer = "mysql";

    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(2) };

    private readonly Operations _operations = new(home);
    private readonly RuntimeStore _store = new(home);

    /** <summary>Newer lines for a server; a server that keeps one version for all lines has none.</summary> */
    public async Task<List<UpgradePath>> ServicePathsAsync(string name)
    {
        var (service, recipe) = Service(name);
        return recipe.Service!.PerLine
            ? Paths(recipe, CurrentVersion(service), (await _store.AvailableAsync(recipe)).Select(offer => offer.Version), recipe.Id == StepwiseServer)
            : [];
    }

    public async Task<List<UpgradePath>> SitePathsAsync(string domain)
    {
        var recipe = home.LoadRecipes()["php"];
        return Paths(recipe, CurrentPhp(Site(domain)).Version, (await _store.AvailableAsync(recipe)).Select(offer => offer.Version), true);
    }

    /** <summary>Lists lines newer than the current one, each with the lines that must not be skipped.</summary> */
    public static List<UpgradePath> Paths(Recipe recipe, string current, IEnumerable<string> offered, bool stepwise)
    {
        var from = RuntimeStore.ParseVersion(Padded(recipe.Line(current)));
        var lines = offered.Select(recipe.Line).Distinct().Where(line => RuntimeStore.ParseVersion(Padded(line)) > from).OrderBy(line => RuntimeStore.ParseVersion(Padded(line))).ToList();
        return [.. lines.Select((line, index) => new UpgradePath(line, stepwise ? lines[..(index + 1)] : [line]))];
    }

    /** <summary>Changes the PHP line of a site step by step and opens the site after each of them.</summary> */
    public async Task<UpgradeResult> UpgradeSiteAsync(string domain, string target)
    {
        var path = Find(await SitePathsAsync(domain), target);
        var recipe = home.LoadRecipes()["php"];
        var notes = new List<string>();
        var completed = new List<string>();
        var previous = Site(domain).Php;
        var reached = CurrentPhp(Site(domain)).Version;
        if (await ProbeAsync(domain) is { } broken)
        {
            throw new VhostelException($"Strona {domain} już teraz zwraca błąd ({broken}), więc nie da się sprawdzić kolejnych wersji. Najpierw ją napraw.");
        }

        var installed = new List<Runtime>();
        var failure = "";
        foreach (var line in path.Steps)
        {
            log(Tr($"{domain}: PHP {line}"));
            try
            {
                if (_store.List("php").All(runtime => recipe.Line(runtime.Version) != line))
                {
                    installed.Add(await _operations.InstallAsync(recipe, line, log, progress));
                }

                if (Site(domain).Xdebug)
                {
                    await Xdebug.EnsureAsync(home, _store.Resolve("php", line), log);
                }

                _operations.SetPhp(domain, line);
                await ReloadAsync(domain);
                failure = await ProbeAsync(domain) ?? "";
            }
            catch (VhostelException exception)
            {
                failure = exception.Message;
            }

            if (failure != "")
            {
                failure = Tr($"PHP {line}: {failure}");
                _operations.SetPhp(domain, previous);
                await ReloadQuietlyAsync(domain, notes);
                break;
            }

            completed.Add(line);
            previous = line;
            reached = _store.Resolve("php", line).Version;
        }

        RemoveUnused(installed, notes);
        return new UpgradeResult(reached, completed, failure, notes);
    }

    /** <summary>Moves all databases of a server to a newer line through SQL copies; the old data directory is kept.</summary> */
    public async Task<UpgradeResult> UpgradeServiceAsync(string name, string target)
    {
        var path = Find(await ServicePathsAsync(name), target);
        var (service, recipe) = Service(name);
        await ReturnToDataLineAsync(service, recipe);
        var notes = new List<string>();
        var completed = new List<string>();
        var failure = "";
        foreach (var line in path.Steps)
        {
            log(Tr($"{name}: {recipe.Name} {line}"));
            try
            {
                await _store.InstallAsync(recipe, line, log, progress);
                notes.Add(await MoveDataAsync(name, recipe, line));
                completed.Add(line);
            }
            catch (VhostelException exception)
            {
                failure = Tr($"{recipe.Name} {line}: {exception.Message}");
                break;
            }
        }

        return new UpgradeResult(CurrentVersion(Service(name).Config), completed, failure, notes);
    }

    /** <summary>The data has to be read by the line that wrote it, also when the settings already name another one.</summary> */
    private async Task ReturnToDataLineAsync(ServiceConfig service, Recipe recipe)
    {
        var line = recipe.Line(CurrentVersion(service));
        if (_store.List(recipe.Id).All(runtime => recipe.Line(runtime.Version) != line))
        {
            await _store.InstallAsync(recipe, line, log, progress);
        }

        if (service.Version == "" || recipe.Line(_store.Resolve(recipe.Id, service.Version).Version) != line)
        {
            var file = _operations.ExistingService(service.Name);
            File.WriteAllText(file, Home.SetScalar(File.ReadAllText(file), "version", line));
        }
    }

    /**
     * <summary>
     * Copies, verifies and switches. Meanwhile the server listens on a port that no site knows,
     * because a row written after its table was copied would be lost.
     * </summary>
     */
    private async Task<string> MoveDataAsync(string name, Recipe recipe, string line)
    {
        const int firstPrivatePort = 47000;
        var file = _operations.ExistingService(name);
        var original = File.ReadAllText(file);
        var address = Service(name).Config.Address is { Length: > 0 } own ? own : home.LoadSettings().Address;
        var closed = Home.SetScalar(original, "port", Ports.Allocate(address, firstPrivatePort, new HashSet<int>()).ToString());
        var data = Path.Combine(home.Data, name);
        var kept = "";
        try
        {
            log(Tr("Na czas przenoszenia baza jest niedostępna dla stron."));
            File.WriteAllText(file, closed);
            await Supervisor.ControlAsync(home, commandLineTool, "restart", name);
            var before = await WaitAsync(name);
            var copies = new List<(DatabaseInfo Database, string File)>();
            foreach (var database in await Databases.InventoryAsync(home, before))
            {
                log(Tr($"Kopia bazy {database.Name}."));
                copies.Add((database, Path.Combine(Backups.Folder(home, name, database.Name), (await Backups.CreateAsync(home, before, database.Name, true)).File)));
            }

            await Supervisor.ControlAsync(home, commandLineTool, "stop", name);
            var target = $"{data}.{before.Version}-{DateTime.Now:yyyyMMddHHmmss}";
            await MoveAsync(data, target);
            kept = target;
            File.WriteAllText(file, Home.SetScalar(closed, "version", line));
            await Supervisor.ControlAsync(home, commandLineTool, "start", name);
            var after = await WaitAsync(name);
            if (recipe.Line(after.Version) != line)
            {
                throw new VhostelException($"Serwer {name} uruchomił się w wersji {after.Version}.");
            }

            await Databases.RestorePasswordAsync(home, after);
            foreach (var (database, copy) in copies)
            {
                log(Tr($"Przenoszenie bazy {database.Name}."));
                await Backups.ImportAsync(home, after, database.Name, copy);
            }

            Compare(copies.Select(copy => copy.Database), await Databases.InventoryAsync(home, after));
            File.WriteAllText(file, Home.SetScalar(original, "version", line));
            await Supervisor.ControlAsync(home, commandLineTool, "restart", name);
            await WaitAsync(name);
            return Tr($"Dane z {before.Version} pozostały w katalogu {kept}. Usuń go, gdy sprawdzisz strony. Konta inne niż administrator trzeba utworzyć ponownie.");
        }
        catch (Exception exception) when (exception is VhostelException or IOException or UnauthorizedAccessException)
        {
            try
            {
                await UndoAsync(name, file, original, data, kept == "" ? null : kept);
            }
            catch (Exception second) when (second is VhostelException or IOException or UnauthorizedAccessException)
            {
                throw new VhostelException($"{exception.Message} Powrót do poprzedniej wersji też się nie udał: {second.Message} Dane są w katalogu {(kept == "" ? data : kept)}.", exception);
            }

            throw exception as VhostelException ?? new VhostelException(exception.Message, exception);
        }
    }

    /** <summary>A missing database or table means that the copy was not complete.</summary> */
    public static void Compare(IEnumerable<DatabaseInfo> before, IReadOnlyCollection<DatabaseInfo> after)
    {
        foreach (var database in before)
        {
            if (after.FirstOrDefault(item => item.Name == database.Name) is not { } copy || copy.Items != database.Items)
            {
                throw new VhostelException($"Baza {database.Name} po przeniesieniu ma inną liczbę tabel.");
            }
        }
    }

    private async Task UndoAsync(string name, string file, string original, string data, string? kept)
    {
        log(Tr($"Powrót do poprzedniej wersji {name}."));
        await Supervisor.ControlAsync(home, commandLineTool, "stop", name);
        File.WriteAllText(file, original);
        if (kept is not null)
        {
            if (Directory.Exists(data))
            {
                await MoveAsync(data, $"{data}.failed-{DateTime.Now:yyyyMMddHHmmss}");
            }

            File.Delete(data + ".incomplete");
            await MoveAsync(kept, data);
        }

        await Supervisor.ControlAsync(home, commandLineTool, "start", name);
    }

    /** <summary>A stopped server releases its files with a short delay.</summary> */
    private static async Task MoveAsync(string source, string target)
    {
        const int attempts = 20;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(source, target);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == attempts)
                {
                    throw new VhostelException($"Nie można przenieść katalogu {source}: {exception.Message}", exception);
                }

                await Task.Delay(500);
            }
        }
    }

    private async Task<Endpoint> WaitAsync(string name)
    {
        const int seconds = 360;
        for (var attempt = 0; attempt < seconds * 2; attempt++)
        {
            if (Services.Endpoints(home).Find(endpoint => endpoint.Name == name) is { } endpoint && Ports.IsListening(endpoint.Address, endpoint.Port))
            {
                return endpoint;
            }

            if (attempt % 4 == 3 && await ControlPipe.SendAsync(home, "snapshot") is { } response
                && System.Text.Json.JsonSerializer.Deserialize<Snapshot>(response)?.Processes.Find(process => process.Name == name) is { State: "failed" } failed)
            {
                throw new VhostelException($"Serwer {name} nie uruchomił się: {failed.Error}");
            }

            await Task.Delay(500);
        }

        throw new VhostelException($"Serwer {name} nie uruchomił się w ciągu {seconds} sekund. Przyczyna jest w dzienniku.");
    }

    /** <summary>Opens the start page the way a browser does; returns a description of the problem or null.</summary> */
    private async Task<string?> ProbeAsync(string domain)
    {
        var response = await ControlPipe.SendAsync(home, "snapshot");
        var snapshot = response is null ? null : System.Text.Json.JsonSerializer.Deserialize<Snapshot>(response);
        var site = snapshot?.Sites.Find(item => item.Domain == domain) ?? throw new VhostelException($"Strona {domain} nie działa. Uruchom Vhostela i spróbuj ponownie.");
        var address = new Uri(site.DirectUrl);
        try
        {
            const int redirects = 6;
            var visited = new HashSet<string>();
            for (var step = 0; ; step++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                // Applications that know their own domain would answer a bare address with a redirect instead of a page.
                request.Headers.Host = domain;
                using var answer = await Http.SendAsync(request);
                if (Judge(answer.StatusCode, await answer.Content.ReadAsStringAsync()) is { } problem)
                {
                    return problem;
                }

                // A redirect to HTTPS of the same page ends the chain, because its path has been visited already.
                if (step == redirects || Next(address, domain, answer.Headers.Location) is not { } next || !visited.Add(address.PathAndQuery) || visited.Contains(next.PathAndQuery))
                {
                    return (int)answer.StatusCode >= 400 ? $"HTTP {(int)answer.StatusCode}" : null;
                }

                address = next;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            return exception.Message;
        }
    }

    /** <summary>Follows a redirect within the same site, through its direct address; null ends the chain.</summary> */
    public static Uri? Next(Uri current, string domain, Uri? location)
    {
        if (location is null || !Uri.TryCreate(current, location, out var target))
        {
            return null;
        }

        return target.Host == current.Host || target.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) ? new Uri(current, target.PathAndQuery) : null;
    }

    /** <summary>PHP reports a fatal error with status 200 when output has already started, hence the content is examined too.</summary> */
    public static string? Judge(HttpStatusCode status, string body)
    {
        if ((int)status >= 500)
        {
            return $"HTTP {(int)status}";
        }

        var text = System.Text.RegularExpressions.Regex.Match(body, @"<b>(?:Fatal error|Parse error)</b>:\s*(.{1,300})");
        return text.Success ? WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(text.Groups[1].Value, "<[^>]*>", "")).Trim() : null;
    }

    private async Task ReloadAsync(string domain)
    {
        var response = await ControlPipe.RequestAsync(home, "reload") ?? throw new VhostelException("Vhostel nie działa.");
        if (response.Split('\n').FirstOrDefault(line => line.StartsWith(domain + ":", StringComparison.Ordinal)) is { } problem)
        {
            throw new VhostelException(problem);
        }
    }

    private async Task ReloadQuietlyAsync(string domain, List<string> notes)
    {
        try
        {
            await ReloadAsync(domain);
        }
        catch (VhostelException exception)
        {
            notes.Add(exception.Message);
        }
    }

    /** <summary>Versions downloaded only to be passed through do not stay on disk.</summary> */
    private void RemoveUnused(List<Runtime> installed, List<string> notes)
    {
        var sites = home.LoadSites();
        var standard = home.LoadSettings().Php;
        foreach (var runtime in installed.Where(runtime => !sites.Any(site => RuntimeStore.Matches(runtime.Version, site.Php == "" ? standard : site.Php))))
        {
            try
            {
                _operations.Uninstall(runtime);
            }
            catch (VhostelException)
            {
                notes.Add(Tr($"PHP {runtime.Version} pozostało na dysku. Możesz je usunąć w zakładce Wersje."));
            }
        }
    }

    private SiteConfig Site(string domain) => home.LoadSites().Find(site => site.Domain == domain) ?? throw new VhostelException($"Nie ma strony {domain}.");

    private Runtime CurrentPhp(SiteConfig site) => _store.Resolve("php", site.Php == "" ? home.LoadSettings().Php : site.Php);

    private string CurrentVersion(ServiceConfig service) => DataFiles.Version(home, service.Name) ?? _store.Resolve(service.Component, service.Version).Version;

    private (ServiceConfig Config, Recipe Recipe) Service(string name)
    {
        _operations.ExistingService(name);
        var service = home.LoadServices().First(item => item.Name == name);
        var recipe = home.LoadRecipes().GetValueOrDefault(service.Component);
        return recipe is { BuiltIn: true, Service.Scheme: "mysql" or "postgres" }
            ? (service, recipe)
            : throw new VhostelException($"Usługa {name} nie wymaga przenoszenia danych między liniami.");
    }

    private static UpgradePath Find(List<UpgradePath> paths, string target) =>
        paths.Find(path => path.Line == target) ?? throw new VhostelException($"Nie można przejść na linię {target}. Dostępne: {string.Join(", ", paths.Select(path => path.Line))}");

    /** <summary>A line such as 17 needs a second number to be comparable.</summary> */
    private static string Padded(string line) => line.Contains('.') ? line : line + ".0";
}
