using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Vhostel.Core;

/**
 * <summary>
 * Resolves the data directory layout and reads the user's configuration.
 * Files owned by the user are created once and never regenerated.
 * </summary>
 */
public sealed partial class Home
{
    private static readonly IDeserializer Reader = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithEnumNamingConvention(HyphenatedNamingConvention.Instance)
        .Build();

    private static readonly ISerializer Writer = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithEnumNamingConvention(HyphenatedNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitDefaults | DefaultValuesHandling.OmitEmptyCollections)
        .Build();

    public Home(string? root = null)
    {
        root ??= Environment.GetEnvironmentVariable("VHOSTEL_HOME");
        if (string.IsNullOrWhiteSpace(root))
        {
            // Everything stays below the program directory, on the drive chosen during installation.
            root = Path.Combine(AppContext.BaseDirectory, "environment");
        }

        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Root.Any(character => !char.IsAscii(character)))
        {
            // PHP for Windows cannot load extensions from such a directory. Projects are not affected.
            throw new VhostelException($"Katalog programu nie może zawierać polskich ani innych znaków spoza ASCII: {Root}");
        }

        try
        {
            CreateLayout();
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VhostelException($"Brak prawa zapisu w katalogu {Root}. Zainstaluj program w innym miejscu albo wskaż katalog danych przez --home.", exception);
        }
    }

    private void CreateLayout()
    {
        foreach (var directory in new[] { Root, Sites, Services, Runtimes, PhpConfig, NginxConfig, Logs, Certs, Generated, Run })
        {
            Directory.CreateDirectory(directory);
        }

        if (!File.Exists(SettingsFile))
        {
            File.WriteAllText(SettingsFile, TranslateComments(ReadDefault("vhostel.yml")));
        }
    }

    public string Root { get; }
    public string SettingsFile => Path.Combine(Root, "vhostel.yml");
    public string Sites => Path.Combine(Root, "sites");
    public string Services => Path.Combine(Root, "services");
    public string Data => Path.Combine(Root, "data");
    public string Runtimes => Path.Combine(Root, "runtimes");
    public string PhpConfig => Path.Combine(Root, "config", "php");
    public string NginxConfig => Path.Combine(Root, "config", "nginx");
    public string Logs => Path.Combine(Root, "logs");
    public string Certs => Path.Combine(Root, "certs");
    public string Generated => Path.Combine(Root, "generated");
    public string Run => Path.Combine(Root, "run");

    /** <summary>Short identifier that keeps separate data directories independent of each other.</summary> */
    public string Key => Hash(Root.ToUpperInvariant());

    public static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];

    public Settings LoadSettings()
    {
        var settings = Parse<Settings>(File.ReadAllText(SettingsFile), SettingsFile);
        Validation.Settings(settings);
        return settings;
    }

    public List<SiteConfig> LoadSites() => LoadSites(false);

    /** <summary>Sites whose files are valid; used where a mistake in one of them must not affect anything else.</summary> */
    public List<SiteConfig> LoadValidSites() => LoadSites(true);

    private List<SiteConfig> LoadSites(bool skipFaulty)
    {
        var sites = new List<SiteConfig>();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(Sites, "*.yml").Order(StringComparer.OrdinalIgnoreCase))
        {
            SiteConfig site;
            try
            {
                site = Parse<SiteConfig>(File.ReadAllText(file), file);
                Validation.Site(site, file);
            }
            catch (VhostelException) when (skipFaulty)
            {
                continue;
            }

            foreach (var name in site.Names)
            {
                if (!names.TryAdd(name, file) && !skipFaulty)
                {
                    throw new VhostelException($"Domena {name} występuje dwa razy: {names[name]} oraz {file}");
                }
            }

            sites.Add(site);
        }

        return sites;
    }

    public string ServiceFile(string name) => Path.Combine(Services, Validation.ServiceName(name) + ".yml");

    public List<ServiceConfig> LoadServices() =>
        [.. Directory.GetFiles(Services, "*.yml")
            .Select(file => ParseService(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file))).OrderBy(service => service.Name, StringComparer.Ordinal)];

    public ServiceConfig ParseService(string yaml, string name)
    {
        var service = Parse<ServiceConfig>(yaml, ServiceFile(name));
        service.Name = name;
        Validation.Service(service);
        return service;
    }

    /** <summary>Own php.ini of a site; it exists only when the site needs one.</summary> */
    public string SiteIniFile(string domain) => Path.Combine(Sites, Validation.Domain(domain) + ".php.ini");

    public string SiteFile(string domain) => Path.Combine(Sites, Validation.Domain(domain) + ".yml");

    public void CreateSite(SiteConfig site)
    {
        Validation.Site(site, "nowa strona");
        var taken = LoadSites().SelectMany(existing => existing.Names)
            .Intersect(site.Names, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (taken is not null || File.Exists(SiteFile(site.Domain)))
        {
            throw new VhostelException($"Domena {taken ?? site.Domain} jest już używana.");
        }

        File.WriteAllText(SiteFile(site.Domain), Writer.Serialize(site) + TranslateComments(ReadDefault("site-help.txt")));
    }

    /** <summary>Changes one top-level scalar while leaving comments and remaining content intact.</summary> */
    public static string SetScalar(string yaml, string key, string value)
    {
        var line = $"{key}: \"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
        var pattern = new Regex($@"^{Regex.Escape(key)}:[^\r\n]*", RegexOptions.Multiline);
        return pattern.IsMatch(yaml) ? pattern.Replace(yaml, _ => line, 1)
            // A key placed before the document marker would form a document of its own.
            : Regex.Replace(yaml, @"\A(---[ \t]*\r?\n)?", match => match.Value + line + "\n");
    }

    public Dictionary<string, Recipe> LoadRecipes()
    {
        var recipes = LoadLayered<Recipe>("recipes", recipe => recipe.Id, (recipe, builtIn) => recipe.BuiltIn = builtIn);
        foreach (var recipe in recipes.Values.Where(r => r.Detect.File == "" || r.Detect.Pattern == ""))
        {
            throw new VhostelException($"Przepis {recipe.Id} nie określa pól detect.file i detect.pattern.");
        }

        return recipes;
    }

    public Dictionary<string, AppRecipe> LoadApps() => LoadLayered<AppRecipe>("apps", app => app.Id);

    public Dictionary<string, Profile> LoadProfiles() => LoadLayered<Profile>("profiles", profile => profile.Id);

    /** <summary>Returns the user's template when present, otherwise the bundled one.</summary> */
    public string LoadTemplate(string name)
    {
        var custom = Path.Combine(Root, "templates", name);
        return File.Exists(custom) ? File.ReadAllText(custom) : ReadDefault($"templates/{name}");
    }

    public static T Parse<T>(string yaml, string origin) where T : new()
    {
        try
        {
            return Reader.Deserialize<T>(yaml) ?? new T();
        }
        catch (YamlException exception)
        {
            var reason = exception.InnerException?.Message ?? exception.Message;
            throw new VhostelException($"Błąd w pliku {origin}, wiersz {exception.Start.Line}: {reason}", exception);
        }
    }

    public static string Serialize(object value) => Writer.Serialize(value);

    public static string ReadDefault(string name)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resource = assembly.GetManifestResourceNames().First(candidate => Normalize(candidate) == name);
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd();
    }

    private Dictionary<string, T> LoadLayered<T>(string kind, Func<T, string> id, Action<T, bool>? mark = null)
        where T : new()
    {
        var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        void Add(string yaml, string origin, bool builtIn)
        {
            var item = Parse<T>(yaml, origin);
            if (!IdPattern().IsMatch(id(item)))
            {
                throw new VhostelException($"Nieprawidłowe pole id w pliku {origin}.");
            }

            mark?.Invoke(item, builtIn);
            result[id(item)] = item;
        }

        foreach (var name in Assembly.GetExecutingAssembly().GetManifestResourceNames()
                     .Select(Normalize).Where(n => n.StartsWith(kind + "/", StringComparison.Ordinal)))
        {
            Add(ReadDefault(name), name, true);
        }

        var directory = Path.Combine(Root, kind);
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.GetFiles(directory, "*.yml"))
            {
                Add(File.ReadAllText(file), file, false);
            }
        }

        return result;
    }

    private static string Normalize(string resource) => resource.Replace('\\', '/');

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex IdPattern();
}
