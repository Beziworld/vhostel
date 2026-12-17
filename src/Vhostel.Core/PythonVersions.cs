using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>Selects a Python version for every project and looks after its virtual environment.</summary> */
public static partial class PythonVersions
{
    public const string Id = "python";

    private static readonly TimeSpan InstallLimit = TimeSpan.FromMinutes(30);

    /** <summary>The order is the same as for Node.js: the site, files of the project, the default version and finally Windows.</summary> */
    public static ToolChoice Choose(Settings settings, RuntimeStore store, SiteConfig site) =>
        NodeVersions.Choose(Id, site.Python, settings.Python, Requested(site.Path), store);

    /** <summary>Reads the release line from .python-version, runtime.txt or pyproject.toml; open ranges give empty texts.</summary> */
    public static (string File, string Version) Requested(string directory)
    {
        foreach (var (file, pattern) in new[] { (".python-version", VersionFile()), ("runtime.txt", RuntimeFile()), ("pyproject.toml", ProjectFile()) })
        {
            if (NodeVersions.Read(Path.Combine(directory, file)) is { } text && pattern.Match(text) is { Success: true } match)
            {
                return (file, match.Groups[1].Value);
            }
        }

        return ("", "");
    }

    /** <summary>Virtual environment of a project, or null; its programs take precedence over every other Python.</summary> */
    public static string? Environment(string project) =>
        new[] { ".venv", "venv" }.Select(name => Path.Combine(project, name)).FirstOrDefault(path => File.Exists(Path.Combine(path, "pyvenv.cfg")));

    /** <summary>Python version inside the virtual environment of a project; empty when there is none.</summary> */
    public static string EnvironmentVersion(string project) =>
        Environment(project) is { } path && Setting(path, "version") is { } version ? version : "";

    /** <summary>Directories of programs, starting with the virtual environment.</summary> */
    public static IEnumerable<string> Directories(string project, Runtime? python)
    {
        if (Environment(project) is { } environment)
        {
            yield return Path.Combine(environment, "Scripts");
        }

        if (python is not null)
        {
            yield return python.Directory;
            yield return Path.Combine(python.Directory, "Scripts");
        }
    }

    public static Dictionary<string, string> Variables(Home home) => new()
    {
        ["PIP_CACHE_DIR"] = Path.Combine(home.Root, "tools", "pip", "cache"),
        ["PIP_DISABLE_PIP_VERSION_CHECK"] = "1",
    };

    /**
     * <summary>
     * Prepares a project before its server starts. A virtual environment remembers the directory of Python it was created with,
     * so after an update within the same line it is pointed at the new one.
     * </summary>
     * <returns>Reason for not starting the server, or null.</returns>
     */
    public static string? Prepare(Home home, string project, Runtime? python)
    {
        if (Environment(project) is not { } environment)
        {
            return python is not null && File.Exists(Path.Combine(project, "requirements.txt"))
                ? Tr("Brakuje pakietów projektu. Zainstaluj je przyciskiem w ustawieniach strony.")
                : null;
        }

        var source = Setting(environment, "home") ?? "";
        if (python is null || !IsManaged(home, source) || SameDirectory(source, python.Directory) || Line(EnvironmentVersion(project)) != Line(python.Version))
        {
            return File.Exists(Path.Combine(source, "python.exe")) ? null
                : Tr($"Środowisko {Path.GetFileName(environment)} używa Pythona {EnvironmentVersion(project)}, którego już nie ma. Pobierz tę wersję albo usuń katalog środowiska i zainstaluj pakiety ponownie.");
        }

        var (code, output) = RuntimeStore.Execute(Path.Combine(python.Directory, "python.exe"), ["-m", "venv", "--upgrade", "--without-pip", environment], project);
        return code == 0 ? null : output;
    }

    /** <summary>Creates the virtual environment when it is missing and installs the packages from requirements.txt.</summary> */
    public static async Task InstallPackagesAsync(Home home, SiteConfig site, Action<string> log)
    {
        var settings = home.LoadSettings();
        var store = new RuntimeStore(home);
        var python = Choose(settings, store, site).Runtime;
        var existing = EnvironmentVersion(site.Path);
        if (existing != "" && python is not null && Line(existing) != Line(python.Version))
        {
            throw new VhostelException($"Środowisko projektu używa Pythona {existing}, a strona {python.Version}. Wybierz tę samą linię albo usuń katalog środowiska i spróbuj ponownie.");
        }

        if (existing != "" && Prepare(home, site.Path, python) is { } problem)
        {
            throw new VhostelException(problem);
        }

        var pool = Plan.BuildPool(home, settings, store, site);
        if (existing == "")
        {
            log(Tr("Tworzę środowisko .venv w katalogu projektu."));
            var (program, arguments) = python is null
                ? (Path.Combine(System.Environment.SystemDirectory, "cmd.exe"), new[] { "/d", "/c", "python", "-m", "venv", ".venv" })
                : (Path.Combine(python.Directory, "python.exe"), ["-m", "venv", ".venv"]);
            await PhpCommand.RunAsync(home, pool, site.Path, arguments, log, InstallLimit, program);
        }

        if (!File.Exists(Path.Combine(site.Path, "requirements.txt")))
        {
            log(Tr("Projekt nie ma pliku requirements.txt, więc nie ma czego instalować. Pakiety dodasz w terminalu strony poleceniem pip install."));
            return;
        }

        var environment = Environment(site.Path) ?? throw new VhostelException("Nie udało się utworzyć środowiska .venv.");
        await PhpCommand.RunAsync(home, pool, site.Path, ["-m", "pip", "install", "-r", "requirements.txt"], log, InstallLimit, Path.Combine(environment, "Scripts", "python.exe"));
    }

    /** <summary>Newest stable release of every line, newest line first.</summary> */
    public static List<NodeLine> Lines(IEnumerable<Offer> offers) =>
        [.. offers.DistinctBy(offer => Line(offer.Version)).Select(offer => new NodeLine(Line(offer.Version), offer.Version, false))];

    private static string Line(string version) => RuntimeStore.Line(version);

    private static bool IsManaged(Home home, string directory) =>
        directory.StartsWith(Path.Combine(home.Runtimes, Id) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool SameDirectory(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    private static string? Setting(string environment, string key) =>
        NodeVersions.Read(Path.Combine(environment, "pyvenv.cfg"))?.Split('\n').Select(line => line.Split('=', 2))
            .FirstOrDefault(parts => parts.Length == 2 && parts[0].Trim() == key)?[1].Trim();

    [GeneratedRegex(@"\A\s*(?:python-|cpython-)?(3\.\d+)(?:\.\d+)?\s*(?:\r?\n|\z)")]
    private static partial Regex VersionFile();

    [GeneratedRegex(@"\A\s*python-(3\.\d+)")]
    private static partial Regex RuntimeFile();

    [GeneratedRegex(@"^\s*requires-python\s*=\s*[""'](?:==|~=)\s*(3\.\d+)(?:\.\*|\.\d+)[""']", RegexOptions.Multiline)]
    private static partial Regex ProjectFile();
}
