using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>Start command proposed for a project that brings its own server.</summary> */
public sealed record AppSuggestion(string Profile, string Command);

/**
 * <summary>
 * Sites served by a program of their own, such as Node.js or Python. Vhostel keeps the program running
 * and tells it the port in the PORT variable, while nginx provides the domain and HTTPS in front of it.
 * </summary>
 */
public static partial class AppServer
{
    /** <summary>The address used by most development servers, which cannot be changed in some of them.</summary> */
    public const string Address = "127.0.0.1";

    public const int FirstPort = 8100;

    /** <summary>Name of the supervised process, shown after the domain.</summary> */
    public const string ProcessName = "server";

    /** <summary>Profiles whose sites need a start command.</summary> */
    public static readonly string[] Profiles = ["node", "python"];

    private static readonly TimeSpan InstallLimit = TimeSpan.FromMinutes(30);

    /** <summary>Recognises a project without PHP; null means that nginx should serve its files as usual.</summary> */
    public static AppSuggestion? Suggest(string path)
    {
        if (new[] { "index.php", "composer.json", "public/index.php" }.Any(file => File.Exists(Path.Combine(path, file))))
        {
            return null;
        }

        return (SuggestNode(path) is { } node ? new AppSuggestion("node", node) : null)
            ?? (SuggestPython(path) is { } python ? new AppSuggestion("python", python) : null);
    }

    /** <summary>Tells whether packages listed in package.json still have to be downloaded.</summary> */
    public static bool NeedsPackages(string path)
    {
        if (Directory.Exists(Path.Combine(path, "node_modules")))
        {
            return false;
        }

        var package = Package(path);
        return Names(package, "dependencies").Concat(Names(package, "devDependencies")).Any();
    }

    /** <summary>Work done before the server starts; a returned text explains why it cannot.</summary> */
    public static string? Prepare(Home home, SitePlan site) => site.Site.Profile switch
    {
        "node" when NeedsPackages(site.Site.Path) => Tr("Brakuje pakietów projektu. Zainstaluj je w ustawieniach strony albo poleceniem npm install."),
        "python" => PythonVersions.Prepare(home, site.Site.Path, site.Pool.Python),
        _ => null,
    };

    /** <summary>Runs npm install with the Node.js version of the site.</summary> */
    public static async Task InstallPackagesAsync(Home home, SiteConfig site, Action<string> log)
    {
        if (!File.Exists(Path.Combine(site.Path, "package.json")))
        {
            throw new VhostelException($"W katalogu {site.Path} nie ma pliku package.json.");
        }

        var pool = Plan.BuildPool(home, home.LoadSettings(), new RuntimeStore(home), site);
        var (program, arguments) = pool.Node is { } node
            ? (Path.Combine(node.Directory, "node.exe"), new[] { NodeVersions.Script(node, "npm"), "install" })
            : (Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/c", "npm", "install"]);
        await PhpCommand.RunAsync(home, pool, site.Path, arguments, log, InstallLimit, program);
    }

    /** <summary>Describes the server of a site in the same way as its background processes.</summary> */
    public static ProcessConfig Process(SiteConfig site) => new() { Command = site.Command, Directory = site.Docroot };

    /** <summary>Adds variables read by common servers; values set by the user take precedence, except for the port.</summary> */
    public static void AddEnvironment(IDictionary<string, string> env, SiteConfig site, int port)
    {
        env["PORT"] = port.ToString();
        env.TryAdd("HOST", Address);
        env.TryAdd("BROWSER", "none");
        env.TryAdd("PYTHONUNBUFFERED", "1");
        // Vite rejects requests for domains it does not know.
        env.TryAdd("__VITE_ADDITIONAL_SERVER_ALLOWED_HOSTS", site.Domain);
    }

    private static string? SuggestNode(string path)
    {
        if (Package(path) is not { } package)
        {
            return null;
        }

        foreach (var script in new[] { "dev", "start" })
        {
            if (package.TryGetProperty("scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Object
                && scripts.TryGetProperty(script, out var value) && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString()!;
                // These tools ignore PORT and HOST.
                var options = PortOption().IsMatch(text) ? $" -- --host {Address} --port %PORT%" : NextDev().IsMatch(text) ? $" -- -H {Address}" : "";
                return $"npm run {script}{options}";
            }
        }

        return File.Exists(Path.Combine(path, "server.js")) ? "node server.js" : null;
    }

    private static string? SuggestPython(string path)
    {
        if (File.Exists(Path.Combine(path, "manage.py")))
        {
            return $"python manage.py runserver {Address}:%PORT%";
        }

        var requirements = string.Join('\n', new[] { "requirements.txt", "pyproject.toml" }.Select(file => Path.Combine(path, file)).Where(File.Exists).Select(File.ReadAllText)).ToLowerInvariant();
        var module = new[] { "app", "main" }.FirstOrDefault(name => File.Exists(Path.Combine(path, name + ".py")));
        return module is null ? null
            : requirements.Contains("fastapi") ? $"python -m uvicorn {module}:app --reload --port %PORT%"
            : requirements.Contains("flask") ? $"python -m flask --app {module} run --debug --port %PORT%"
            : null;
    }

    private static JsonElement? Package(string path)
    {
        var file = Path.Combine(path, "package.json");
        try
        {
            return File.Exists(file) && JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(file)) is { ValueKind: JsonValueKind.Object } package ? package : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Names(JsonElement? package, string section) =>
        package is { } root && root.TryGetProperty(section, out var items) && items.ValueKind == JsonValueKind.Object ? items.EnumerateObject().Select(item => item.Name) : [];

    [GeneratedRegex(@"(?:^|[\s&])(?:vite|astro|ng)(?:\s+(?:dev|serve|preview|start)\b|\s*$|\s+-)")]
    private static partial Regex PortOption();

    [GeneratedRegex(@"(?:^|[\s&])next\s+(?:dev|start)\b")]
    private static partial Regex NextDev();
}
