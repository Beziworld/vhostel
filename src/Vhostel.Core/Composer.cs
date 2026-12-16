using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>Composer installed for one of its release lines.</summary> */
public sealed record ComposerTool(string Line, string Version, string File);

/**
 * <summary>
 * Composer as a part of the environment. It is downloaded together with PHP, is available as the command "composer"
 * in the terminal and in background processes of every site, and keeps its files in the data directory.
 * </summary>
 */
public static partial class Composer
{
    public const string Id = "composer";
    private const string Newest = "stable";

    /** <summary>Long-term line for PHP older than 7.2.5.</summary> */
    private const string Legacy = "2.2";
    private static readonly TimeSpan CommandLimit = TimeSpan.FromMinutes(40);

    public static List<ComposerTool> Installed(Home home) => [.. new[] { Newest, Legacy }.Select(line => Find(home, line)).OfType<ComposerTool>()];

    /** <summary>Directory with the command for a PHP version, or an empty text while Composer is not downloaded.</summary> */
    public static string Directory(Home home, Runtime php) => Find(home, LineFor(php.Version)) is { } tool ? Path.GetDirectoryName(tool.File)! : "";

    /** <summary>Returns Composer that fits a PHP version, downloading it first when needed.</summary> */
    public static async Task<ComposerTool> EnsureAsync(Home home, Runtime php)
    {
        var line = LineFor(php.Version);
        return Find(home, line) ?? await InstallAsync(home, line, (await AvailableAsync())[line]);
    }

    /** <summary>Newest published version of every line.</summary> */
    public static async Task<Dictionary<string, string>> AvailableAsync() => ParseVersions(await RuntimeStore.GetTextAsync(new Uri("https://getcomposer.org/versions")));

    public static Dictionary<string, string> ParseVersions(string json)
    {
        using var document = JsonDocument.Parse(json);
        var versions = document.RootElement.GetProperty("stable").EnumerateArray().Select(item => item.GetProperty("version").GetString()!).Where(version => VersionPattern().IsMatch(version)).ToList();
        string Latest(Func<string, bool> filter) => versions.Where(filter).MaxBy(RuntimeStore.ParseVersion) ?? throw new VhostelException("Lista wersji Composera ma nieznany układ.");
        return new() { [Newest] = Latest(_ => true), [Legacy] = Latest(version => RuntimeStore.Matches(version, Legacy)) };
    }

    /** <summary>Downloads a version and makes it the current one of its line.</summary> */
    public static async Task<ComposerTool> InstallAsync(Home home, string line, string version)
    {
        var folder = System.IO.Directory.CreateDirectory(Folder(home, line)).FullName;
        var file = Path.Combine(folder, $"composer-{version}.phar");
        var url = $"https://getcomposer.org/download/{version}/composer.phar";
        await RuntimeStore.EnsureFileAsync(url, url + ".sha256sum", file);

        // The command is written last, so it never points at a missing file.
        await File.WriteAllTextAsync(Path.Combine(folder, "composer.bat"), $"@php \"%~dp0composer-{version}.phar\" %*\r\n");
        foreach (var old in System.IO.Directory.GetFiles(folder, "composer-*.phar").Where(item => item != file))
        {
            try
            {
                File.Delete(old);
            }
            catch (IOException)
            {
                // A command that is running keeps its file; the next update removes it.
            }
        }

        return new ComposerTool(line, version, file);
    }

    /** <summary>Keeps settings and the package cache next to the program instead of the user profile.</summary> */
    public static Dictionary<string, string> Environment(Home home) => new()
    {
        ["COMPOSER_HOME"] = Path.Combine(home.Root, "tools", "composer"),
        ["COMPOSER_CACHE_DIR"] = Path.Combine(home.Root, "tools", "composer", "cache"),
        ["COMPOSER_PROCESS_TIMEOUT"] = "1800",
    };

    /** <summary>Accepts vendor/name with an optional version, and nothing that could act as an option.</summary> */
    public static bool IsPackage(string text) => PackagePattern().IsMatch(text);

    /** <summary>Runs one of the everyday commands in the project of a site, with the PHP version and settings of that site.</summary> */
    public static async Task RunForSiteAsync(Home home, SiteConfig site, string command, string package, Action<string> log)
    {
        if (!File.Exists(Path.Combine(site.Path, "composer.json")))
        {
            throw new VhostelException($"W katalogu {site.Path} nie ma pliku composer.json.");
        }

        if (command is not ("install" or "update" or "require" or "remove"))
        {
            throw new VhostelException($"Nieznana operacja {command}.");
        }

        var named = command is "require" or "remove";
        if (named && !IsPackage(package))
        {
            throw new VhostelException($"Nieprawidłowa nazwa pakietu Composera: {package}. Przykład: laravel/laravel");
        }

        // Scripts of packages need tools and caches from outside of the project.
        site.Isolate = false;
        site.Ini += "\nmemory_limit = -1\ndisplay_errors = stderr\n";
        new Certificates(home).WriteBundle();
        await RunAsync(home, Plan.BuildPool(home, home.LoadSettings(), new RuntimeStore(home), site), site.Path, named ? [command, package] : [command], log);
    }

    public static async Task RunAsync(Home home, Pool pool, string directory, IEnumerable<string> arguments, Action<string> log)
    {
        var tool = await EnsureAsync(home, pool.Php);
        await PhpCommand.RunAsync(home, pool, directory, [tool.File, .. arguments, "--no-interaction", "--no-progress", "--no-ansi"], log, CommandLimit);
    }

    private static string LineFor(string php) => RuntimeStore.ParseVersion(php) < new Version(7, 2, 5) ? Legacy : Newest;

    private static string Folder(Home home, string line) => Path.Combine(home.Root, "tools", "composer-" + line);

    private static ComposerTool? Find(Home home, string line)
    {
        var folder = Folder(home, line);
        var command = Path.Combine(folder, "composer.bat");
        return File.Exists(command) && FilePattern().Match(File.ReadAllText(command)) is { Success: true } match && Path.Combine(folder, match.Value) is var file && File.Exists(file)
            ? new ComposerTool(line, match.Groups[1].Value, file)
            : null;
    }

    [GeneratedRegex(@"\A\d+\.\d+\.\d+\z")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"composer-(\d+\.\d+\.\d+)\.phar")]
    private static partial Regex FilePattern();

    [GeneratedRegex(@"\A[a-z0-9]([_.-]?[a-z0-9]+)*/[a-z0-9](([_.]|-{1,2})?[a-z0-9]+)*(:[A-Za-z0-9.^~*@_-]+)?\z", RegexOptions.NonBacktracking)]
    private static partial Regex PackagePattern();
}
