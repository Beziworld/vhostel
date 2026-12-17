using System.Security.Cryptography;
using System.Text;

namespace Vhostel.Core;

/** <summary>A group of PHP workers shared by all sites with an identical effective configuration.</summary> */
public sealed record Pool(string Key, Runtime Php, string Ini, IReadOnlyDictionary<string, string> Env, int Workers)
{
    /** <summary>PHP for Windows manages its own worker processes since 7.1; older lines need one port per worker.</summary> */
    public bool ManagesWorkers => RuntimeStore.ParseVersion(Php.Version) >= new Version(7, 1);

    /** <summary>Directories searched for programs before the one of PHP, separated by semicolons.</summary> */
    public string Tools { get; init; } = "";

    /** <summary>Node.js downloaded by Vhostel, or null when the one from Windows is used.</summary> */
    public Runtime? Node { get; init; }

    /** <summary>Python downloaded by Vhostel, or null when the one from Windows is used.</summary> */
    public Runtime? Python { get; init; }

    /** <summary>Stands for PHP in sites that only forward traffic.</summary> */
    public static readonly Pool None = new("", new Runtime("php", "0", "", "", ""), "", new Dictionary<string, string>(), 0);

    public int PortCount => ManagesWorkers ? 1 : Workers;

    public string IniDirectory(Home home) => Path.Combine(home.Generated, "php", Key);

    public void WriteIni(Home home)
    {
        var directory = Directory.CreateDirectory(IniDirectory(home)).FullName;
        File.WriteAllText(Path.Combine(directory, "php.ini"), $"{Ini}\n[PHP]\nopcache.cache_id = \"{Key}\"\n");
    }

    /** <summary>Environment that makes both php.exe and php-cgi.exe use this pool's configuration.</summary> */
    public Dictionary<string, string> ProcessEnvironment(Home home)
    {
        var env = new Dictionary<string, string>(Env, StringComparer.OrdinalIgnoreCase)
        {
            ["PHPRC"] = IniDirectory(home),
            ["PHP_INI_SCAN_DIR"] = "",
            ["PATH"] = (Tools == "" ? "" : Tools + ";") + Php.Directory + ";" + Environment.GetEnvironmentVariable("PATH"),
        };
        foreach (var (key, value) in NodeVersions.Environment(home, Node).Concat(PythonVersions.Variables(home)))
        {
            env.TryAdd(key, value);
        }

        var openssl = Path.Combine(Php.Directory, "extras", "ssl", "openssl.cnf");
        if (File.Exists(openssl))
        {
            env.TryAdd("OPENSSL_CONF", openssl);
        }

        return env;
    }
}

public sealed record SitePlan(SiteConfig Site, Profile Profile, Pool Pool, string DocumentRoot)
{
    /** <summary>Loopback address reserved for this site, which works without an entry in the hosts file.</summary> */
    public string DirectAddress { get; init; } = "";

    /** <summary>Port on which the server of the project accepts requests; meaningful only for sites with a command.</summary> */
    public int AppPort { get; init; }
}

/** <summary>The complete desired state computed from configuration files.</summary> */
public sealed record Plan(Settings Settings, Runtime? Server, List<SitePlan> Sites, List<string> Problems)
{
    /** <summary>Domain of the site reachable through the public tunnel, or an empty text.</summary> */
    public string Shared { get; init; } = "";

    public Runtime? Apache { get; init; }

    public IEnumerable<SitePlan> ApacheSites => Sites.Where(site => site.Site.UsesApache);

    public Runtime Nginx => Server ?? throw new VhostelException("Brak nginx. Pobierz go w zakładce Wersje albo poleceniem: vhostel install nginx");

    public IEnumerable<Pool> Pools => Sites.Where(site => site.Site.UsesPhp).Select(site => site.Pool).DistinctBy(pool => pool.Key);

    /** <summary>Builds the desired state; a faulty site is reported and skipped so that the others keep working.</summary> */
    public static Plan Build(Home home)
    {
        var settings = home.LoadSettings();
        var store = new RuntimeStore(home);
        var profiles = home.LoadProfiles();
        var sites = new List<SitePlan>();
        var problems = new List<string>();
        foreach (var site in home.LoadSites().Where(site => site.Enabled).Concat(BundledSites(home, settings, store)))
        {
            try
            {
                sites.Add(BuildSite(home, settings, store, profiles, site));
            }
            catch (VhostelException exception)
            {
                problems.Add($"{site.Domain}: {exception.Message}");
            }
        }

        var addresses = DirectAddresses(sites.Select(site => site.Site.Domain), settings.Address);
        sites = [.. sites.Select(site => site with { DirectAddress = addresses[site.Site.Domain] })];
        return new Plan(settings, store.List("nginx").Count == 0 ? null : store.Resolve("nginx", settings.Nginx), sites, problems)
        {
            Apache = store.List(ApacheConfig.Server).FirstOrDefault(),
        };
    }

    /** <summary>Derives addresses from domain names, so that they stay the same when other sites come and go.</summary> */
    public static Dictionary<string, string> DirectAddresses(IEnumerable<string> domains, string reserved)
    {
        const int count = 254 * 254;
        var taken = new HashSet<string> { reserved };
        var result = new Dictionary<string, string>();
        foreach (var domain in domains.Order(StringComparer.Ordinal))
        {
            var index = (int)(BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(domain))) % count);
            string address;
            do
            {
                address = $"127.77.{1 + index / 254}.{1 + index % 254}";
                index = (index + 1) % count;
            }
            while (!taken.Add(address));

            result[domain] = address;
        }

        return result;
    }

    /** <summary>Sites provided by installed tools; a user site with the same domain takes precedence.</summary> */
    public static List<SiteConfig> BundledSites(Home home, Settings settings, RuntimeStore store)
    {
        var tools = new[] { "phpmyadmin", "adminer" }.Select(id => store.List(id).FirstOrDefault()).OfType<Runtime>().ToList();
        if (tools.Count == 0)
        {
            return [];
        }

        // Both tools support PHP 7.4 and newer, which may differ from the default version of the sites.
        var php = store.List("php").FirstOrDefault(runtime => RuntimeStore.ParseVersion(runtime.Version) >= new Version(7, 4));
        var taken = home.LoadSites().SelectMany(site => site.Names).ToHashSet();
        return [.. tools.Select(tool => new SiteConfig
        {
            Domain = $"{tool.Id}.{settings.Tld}", Path = tool.Directory, Profile = "php", Php = php?.Version ?? "8.5", Workers = 2,
            // phpMyAdmin builds a full trace for every notice, and newer PHP versions report thousands of deprecated calls per page.
            Ini = "display_errors = Off\nerror_reporting = E_ALL & ~E_DEPRECATED",
            Allow = tool.Id == "phpmyadmin"
                ? [Path.Combine(home.Generated, "phpmyadmin.php"), Path.Combine(home.Root, "config", "phpmyadmin.php"), Path.Combine(home.Run, "phpmyadmin")]
                : [],
        }).Where(site => !taken.Contains(site.Domain))];
    }

    public static SitePlan BuildSite(Home home, Settings settings, RuntimeStore store, Dictionary<string, Profile> profiles, SiteConfig site)
    {
        if (site.UsesProxy)
        {
            ProxyTarget.Parse(site.Proxy).Verify(settings, site);
            return new SitePlan(site, new Profile { Id = ProxyTarget.Profile }, Pool.None, "");
        }

        if (!Directory.Exists(site.Path))
        {
            throw new VhostelException($"Katalog nie istnieje: {site.Path}");
        }

        if (site.UsesApache && store.List(ApacheConfig.Server).Count == 0)
        {
            throw new VhostelException("Brak serwera Apache. Pobierz go w zakładce Usługi albo poleceniem: vhostel install apache");
        }

        var profile = site.Profile == ""
            ? DetectProfile(profiles.Values, site.Path)
            : profiles.GetValueOrDefault(site.Profile) ?? throw new VhostelException($"Nieznany profil {site.Profile}. Dostępne: {string.Join(", ", profiles.Keys)}");
        var root = Path.GetFullPath(Path.Combine(site.Path, site.Docroot == "" ? profile.Docroot : site.Docroot));
        if (!Directory.Exists(root))
        {
            throw new VhostelException($"Root folder nie istnieje: {root}");
        }

        var relative = Path.GetRelativePath(site.Path, root);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            throw new VhostelException($"Root folder musi leżeć wewnątrz katalogu strony: {root}");
        }

        return new SitePlan(site, profile, BuildPool(home, settings, store, site), root);
    }

    public static Pool BuildPool(Home home, Settings settings, RuntimeStore store, SiteConfig site)
    {
        var php = store.Resolve("php", site.Php == "" ? settings.Php : site.Php);
        var ini = PhpIni.Build(home, php, settings, site);
        var workers = site.Workers == 0 ? settings.Workers : site.Workers;
        var env = string.Join('\n', site.Env.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
        var node = NodeVersions.Choose(settings, store, site).Runtime;
        var python = PythonVersions.Choose(settings, store, site).Runtime;
        return new Pool(Home.Hash($"{php.Directory}\n{workers}\n{env}\n{ini}"), php, ini, site.Env, workers)
        {
            Node = node,
            Python = python,
            Tools = string.Join(';', PythonVersions.Directories(site.Path, python).Concat(NodeVersions.Directories(home, node)).Append(Composer.Directory(home, php)).Where(directory => directory != "")),
        };
    }

    /** <summary>Directories of a project that look like its public part; a dot stands for the project itself.</summary> */
    public static List<string> PublicDirectories(string path) =>
        [.. new[] { ".", "public", "web", "public_html", "htdocs", "www", "webroot", "pub", "html" }
            .Where(name => new[] { "index.php", "index.html" }.Any(file => File.Exists(Path.Combine(path, name, file))))];

    /**
     * <summary>
     * Recommends Apache for projects with their own rules in .htaccess. Laravel and Symfony ship such a file
     * as well, but their profiles already contain the same rules for nginx.
     * </summary>
     */
    public static string RecommendServer(string documentRoot, string profile) =>
        profile is not ("laravel" or "symfony") && File.Exists(Path.Combine(documentRoot, ".htaccess")) ? ApacheConfig.Server : "nginx";

    public static Profile DetectProfile(IEnumerable<Profile> profiles, string path) =>
        profiles.OrderBy(profile => profile.Priority)
            .First(profile => !profile.Manual && profile.Detect.All(item => Path.Exists(Path.Combine(path, item))));
}
