using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>What to install and where. Empty values are chosen by the program.</summary> */
public sealed record AppRequest(string App, string Path, string Domain)
{
    public string Version { get; init; } = "";
    public string Php { get; init; } = "";

    /** <summary>Name of a database service; a dash installs the application without a database.</summary> */
    public string DatabaseServer { get; init; } = "";

    /** <summary>Composer package installed instead of an application from the catalogue.</summary> */
    public string Package { get; init; } = "";
}

/** <summary>An installed application; Database is null when it works without one.</summary> */
public sealed record AppResult(string Domain, string Path, string Php, Endpoint? Database, string DatabaseName, bool Configured, List<string> Warnings);

/** <summary>Installs applications from the catalogue or from any Composer package as ready-to-open sites.</summary> */
public sealed partial class AppCatalog(Home home, string commandLineTool, Action<string> log, Action<int>? progress = null)
{
    public const string NoDatabase = "-";
    private const string Optional = "optional";
    private const string DefaultDatabase = "mariadb";

    /** <summary>Lowest PHP offered for packages whose requirements are not described by the catalogue.</summary> */
    private const string PackagePhp = "8.4";

    private static readonly TimeSpan CommandLimit = TimeSpan.FromMinutes(40);

    private readonly Operations _operations = new(home);
    private readonly RuntimeStore _store = new(home);

    public static AppRecipe Find(Home home, string id) =>
        home.LoadApps().GetValueOrDefault(id) ?? throw new VhostelException($"Nie ma aplikacji {id} w katalogu. Listę pokaże: vhostel app list");

    /** <summary>Directory proposed for a new site; projects do not have to stay there.</summary> */
    public static string SuggestPath(Home home, string domain) => Path.Combine(home.Root, "www", domain);

    public async Task<AppResult> InstallAsync(AppRequest request)
    {
        // Two installations could choose the same directory, domain or database name and remove the result of each other.
        using var exclusive = Reserve();
        var app = request.Package == "" ? Find(home, request.App) : Package(request.Package);
        var domain = Validation.Domain(request.Domain.Trim().ToLowerInvariant());
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Path));
        if (home.LoadSites().Any(site => site.Names.Contains(domain)))
        {
            throw new VhostelException($"Strona {domain} już istnieje.");
        }

        if (File.Exists(path) || (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()))
        {
            throw new VhostelException($"Katalog {path} nie jest pusty. Aplikację można zainstalować tylko w nowym albo pustym katalogu.");
        }

        var php = await EnsurePhpAsync(app, request.Php);
        var server = await EnsureDatabaseServerAsync(app, request.DatabaseServer);
        var created = "";
        var added = false;
        try
        {
            await (app.Package != "" ? CreateProjectAsync(app, php, request.Version, path) : UnpackAsync(app, request.Version, path));
            if (server is not null)
            {
                var name = await FreeNameAsync(server, Databases.Suggest(domain));
                await Databases.CreateAsync(home, server, name);
                created = name;
                log(Tr($"Utworzono bazę {name}."));
            }

            var configured = Configure(app, path, server, created);
            var warnings = new List<string>();
            if (server is not null && app.Migrate.Count > 0)
            {
                await TryAsync(warnings, () => RunPhpAsync(php, path, app.Migrate));
            }

            var site = _operations.AddSite(path, domain, RuntimeStore.Line(php.Version), app.Profile == "" ? null : app.Profile, app.Docroot == "" ? null : app.Docroot).Site;
            added = true;
            if (server is not null)
            {
                _operations.LinkDatabase(site.Domain, server.Name, created);
            }

            return new AppResult(domain, path, php.Version, server, created, configured, warnings);
        }
        catch
        {
            await CleanUpAsync(path, server, created, added ? domain : "");
            throw;
        }
    }

    private FileStream Reserve()
    {
        try
        {
            return new FileStream(Path.Combine(home.Run, "install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new VhostelException("Trwa instalacja innej aplikacji. Poczekaj, aż się zakończy.", exception);
        }
    }

    private static AppRecipe Package(string package) => Composer.IsPackage(package)
        ? new AppRecipe { Id = "package", Name = package, Package = package, Php = PackagePhp, Database = Optional }
        : throw new VhostelException($"Nieprawidłowa nazwa pakietu Composera: {package}. Przykład: laravel/laravel");

    private static async Task TryAsync(List<string> warnings, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (VhostelException exception)
        {
            warnings.Add(exception.Message);
        }
    }

    /** <summary>Uses the default PHP when the application accepts it, then the newest installed one, then downloads a suitable line.</summary> */
    private async Task<Runtime> EnsurePhpAsync(AppRecipe app, string wanted)
    {
        var minimum = RuntimeStore.ParseVersion(app.Php);
        if (wanted != "")
        {
            var chosen = _store.Resolve("php", wanted);
            return RuntimeStore.ParseVersion(chosen.Version) >= minimum
                ? chosen
                : throw new VhostelException($"{app.Name} wymaga PHP {app.Php} lub nowszego.");
        }

        var installed = _store.List("php").Where(runtime => RuntimeStore.ParseVersion(runtime.Version) >= minimum).ToList();
        var standard = home.LoadSettings().Php;
        if ((installed.Find(runtime => standard != "" && RuntimeStore.Matches(runtime.Version, standard)) ?? installed.FirstOrDefault()) is { } suitable)
        {
            return suitable;
        }

        log(Tr($"{app.Name} wymaga PHP {app.Php}. Pobieranie tej wersji."));
        return await _operations.InstallAsync(home.LoadRecipes()["php"], app.Php, log, progress);
    }

    private async Task<Endpoint?> EnsureDatabaseServerAsync(AppRecipe app, string wanted)
    {
        if (app.Database == "" || wanted == NoDatabase || (app.Database == Optional && wanted == ""))
        {
            return null;
        }

        var recipes = home.LoadRecipes();
        var candidates = home.LoadServices().Where(service => recipes.GetValueOrDefault(service.Component)?.Service?.Scheme is { } scheme
            && (scheme == "mysql" || (app.Database == Optional && scheme == "postgres"))).Select(service => service.Name).ToList();
        if (wanted != "" && !candidates.Contains(wanted))
        {
            throw new VhostelException($"{app.Name} nie może użyć usługi {wanted}. Potrzebny jest serwer MariaDB albo MySQL.");
        }

        var name = wanted != "" ? wanted : candidates.FirstOrDefault(IsRunning) ?? candidates.FirstOrDefault();
        if (name is null)
        {
            log(Tr($"{app.Name} wymaga bazy danych. Pobieranie MariaDB."));
            await _operations.InstallAsync(recipes[DefaultDatabase], "", log, progress);
            name = DefaultDatabase;
        }

        if (!IsRunning(name))
        {
            await Supervisor.ControlAsync(home, commandLineTool, "start", name);
            for (var attempt = 0; attempt < 60 && !IsRunning(name); attempt++)
            {
                await Task.Delay(500);
            }
        }

        return Databases.Running(home, name);
    }

    private bool IsRunning(string service) =>
        Services.Endpoints(home).Find(endpoint => endpoint.Name == service) is { } endpoint && Ports.IsListening(endpoint.Address, endpoint.Port);

    /** <summary>A new application never receives a database that already belongs to something else.</summary> */
    private async Task<string> FreeNameAsync(Endpoint server, string suggestion)
    {
        const int longest = 60;
        suggestion = suggestion[..Math.Min(longest, suggestion.Length)];
        var taken = (await Databases.ListAsync(home, server)).Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Enumerable.Range(1, 99).Select(number => number == 1 ? suggestion : $"{suggestion}_{number}").First(name => !taken.Contains(name));
    }

    private async Task UnpackAsync(AppRecipe app, string version, string path)
    {
        // The unpacked files wait on the target drive, where moving them does not copy any data.
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new VhostelException($"Nieprawidłowy katalog: {path}")).FullName;
        var staging = Path.Combine(parent, $".vhostel-{Guid.NewGuid():N}");
        var inner = staging + "-inner";
        var archive = Path.Combine(home.Run, $"download-{Guid.NewGuid():N}.zip");
        try
        {
            await _store.DownloadAsync(app.AsRecipe(), version, archive, log, progress);
            log(Tr("Rozpakowywanie."));
            await Task.Run(() => ZipFile.ExtractToDirectory(archive, app.Inner == "" ? staging : inner));
            if (app.Inner != "")
            {
                await Task.Run(() => ZipFile.ExtractToDirectory(Path.Combine(inner, app.Inner), staging));
            }

            var content = ContentOf(staging, app);
            if (Directory.Exists(path))
            {
                Directory.Delete(path);
            }

            await MoveAsync(content, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new VhostelException($"Nie udało się rozpakować {app.Name}: {exception.Message}", exception);
        }
        finally
        {
            File.Delete(archive);
            DeleteQuietly(staging);
            DeleteQuietly(inner);
        }
    }

    /** <summary>Directory with the application: the one named by the recipe, or the only directory of the archive.</summary> */
    public static string ContentOf(string directory, AppRecipe app)
    {
        if (app.Root != "")
        {
            var named = Directory.GetDirectories(directory, app.Root).Concat(Directory.GetDirectories(directory).SelectMany(item => Directory.GetDirectories(item, app.Root)));
            return named.FirstOrDefault() ?? throw new VhostelException($"Archiwum {app.Name} ma nieznany układ: brak katalogu {app.Root}.");
        }

        return Directory.GetFileSystemEntries(directory) is [var single] && Directory.Exists(single) ? single : directory;
    }

    /** <summary>An antivirus program may hold freshly written files for a moment.</summary> */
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
            catch (Exception exception) when (attempt < attempts && exception is IOException or UnauthorizedAccessException && !Directory.Exists(target))
            {
                await Task.Delay(500);
            }
        }
    }

    private async Task CreateProjectAsync(AppRecipe app, Runtime php, string version, string path)
    {
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new VhostelException($"Nieprawidłowy katalog: {path}")).FullName;
        log(Tr($"Composer pobiera {app.Package} i zależności. Może to potrwać kilka minut."));
        var package = version == "" || app.Package.Contains(':') ? app.Package : $"{app.Package}:{version}";
        if (!Composer.IsPackage(package))
        {
            throw new VhostelException($"Nieprawidłowa nazwa pakietu Composera: {package}. Przykład: laravel/laravel");
        }

        await Composer.RunAsync(home, ProjectPool(php, parent), parent, ["create-project", "--prefer-dist", package, path], log);
    }

    /** <summary>Runs a PHP script with the settings of a regular site.</summary> */
    private Task RunPhpAsync(Runtime php, string directory, IReadOnlyList<string> arguments) => PhpCommand.RunAsync(home, ProjectPool(php, directory), directory, arguments, log, CommandLimit);

    private Pool ProjectPool(Runtime php, string directory) =>
        Plan.BuildPool(home, home.LoadSettings(), _store, new SiteConfig { Domain = "installer", Path = directory, Php = php.Version, Isolate = false, Ini = "memory_limit = -1\ndisplay_errors = stderr" });

    /**
     * <summary>Prepares configuration files shipped as examples.</summary>
     * <returns>True when connection details of the database were written.</returns>
     */
    public static bool Configure(AppRecipe app, string path, Endpoint? server, string database)
    {
        var written = false;
        foreach (var file in app.Files.Where(file => !file.Database || server is not null))
        {
            var target = Path.Combine(path, file.To);
            var source = Path.Combine(path, file.From);
            if (file.From != "" && !File.Exists(source))
            {
                throw new VhostelException($"W {app.Name} nie ma pliku {file.From}. Układ tej wersji jest inny niż opisany w katalogu aplikacji.");
            }

            var text = file.From == "" ? "" : File.ReadAllText(source);
            foreach (var (key, value) in file.Replace)
            {
                // Every occurrence is filled separately, because random values must differ.
                var parts = text.Split(key);
                text = parts[0] + string.Concat(parts.Skip(1).Select(part => Fill(value, server, Quoted(server), database) + part));
            }

            foreach (var (key, value) in file.Env)
            {
                text = SetVariable(text, key, Fill(value, server, server?.Password ?? "", database));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, text);
            written |= file.Database;
        }

        return written;
    }

    /** <summary>Password escaped for a PHP string in single quotes.</summary> */
    private static string Quoted(Endpoint? server) => (server?.Password ?? "").Replace(@"\", @"\\").Replace("'", @"\'");

    private static string Fill(string template, Endpoint? server, string password, string database) => template
        .Replace("{{driver}}", server?.Scheme == "postgres" ? "pgsql" : "mysql").Replace("{{address}}", server?.Address).Replace("{{port}}", server?.Port.ToString())
        .Replace("{{user}}", server?.Scheme == "postgres" ? "postgres" : "root").Replace("{{database}}", database)
        .Replace("{{random}}", RandomNumberGenerator.GetHexString(64, true)).Replace("{{password}}", password);

    /** <summary>Sets a variable of a .env file, including one that is commented out.</summary> */
    public static string SetVariable(string text, string key, string value)
    {
        value = value.AsSpan().IndexOfAny(" #\"'\\$") >= 0 ? $"\"{value.Replace(@"\", @"\\").Replace("\"", "\\\"").Replace("$", "\\$")}\"" : value;
        var pattern = new Regex($@"^[ \t]*#?[ \t]*{Regex.Escape(key)}=[^\r\n]*", RegexOptions.Multiline);
        return pattern.IsMatch(text) ? pattern.Replace(text, _ => $"{key}={value}", 1) : $"{text.TrimEnd()}\n{key}={value}\n";
    }

    /** <summary>Removes what a failed installation left behind. The directory was empty before, so nothing else can be lost.</summary> */
    private async Task CleanUpAsync(string path, Endpoint? server, string database, string domain)
    {
        if (domain != "")
        {
            File.Delete(home.SiteFile(domain));
        }

        await Task.Run(() => DeleteQuietly(path));
        if (server is not null && database != "")
        {
            await TryAsync([], () => Databases.DropAsync(home, server, database));
        }
    }

    private static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).Where(file => file.IsReadOnly))
                {
                    file.IsReadOnly = false;
                }

                Directory.Delete(directory, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file held by another program stays; the original problem is reported instead.
        }
    }
}
