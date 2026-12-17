using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>A site found in another local environment. Path is the project and Docroot its public directory.</summary> */
public sealed record FoundSite(string Source, string Domain, string Path, string Docroot)
{
    /** <summary>Those programs serve everything with Apache, so projects with their own .htaccess rules need it here as well.</summary> */
    public string Server { get; init; } = "nginx";
}

/** <summary>Finds sites of XAMPP, Laragon and WampServer. Their files are only read.</summary> */
public static partial class SiteImport
{
    private static readonly string[] PublicNames = ["public", "web", "public_html", "htdocs", "www", "webroot", "pub", "html"];

    /** <summary>Pages and tools shipped with those programs.</summary> */
    private static readonly string[] Bundled = ["dashboard", "img", "webalizer", "xampp", "phpmyadmin", "wampthemes", "wamplangues"];

    /** <summary>Installations in their usual directories on all local drives.</summary> */
    public static List<string> Locate() =>
        [.. DriveInfo.GetDrives().Where(drive => drive is { DriveType: DriveType.Fixed, IsReady: true })
            .SelectMany(drive => new[] { "xampp", "laragon", "wamp64", "wamp" }.Select(name => Path.Combine(drive.Name, name))).Where(Directory.Exists)];

    /** <summary>Lists sites of the given installations that are not added yet.</summary> */
    public static List<FoundSite> Find(Home home, IEnumerable<string> installations)
    {
        var settings = home.LoadSettings();
        var sites = home.LoadSites();
        var domains = sites.SelectMany(site => site.Names).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = sites.Where(site => !site.UsesProxy).Select(site => Normalise(site.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<FoundSite>();
        foreach (var installation in installations)
        {
            foreach (var site in Read(installation, settings.Tld))
            {
                if (paths.Add(Normalise(site.Path)) && domains.Add(site.Domain))
                {
                    result.Add(site with { Server = Plan.RecommendServer(System.IO.Path.Combine(site.Path, site.Docroot), Plan.DetectProfile(home.LoadProfiles().Values, site.Path).Id) });
                }
            }
        }

        return result;
    }

    private static IEnumerable<FoundSite> Read(string installation, string tld)
    {
        var source = Path.GetFileName(Path.TrimEndingDirectorySeparator(installation));
        foreach (var file in Configurations(installation))
        {
            foreach (var (name, directory) in ParseVirtualHosts(File.ReadAllText(file)))
            {
                var root = Path.IsPathRooted(directory) ? Path.GetFullPath(directory) : "";
                if (root != "" && Directory.Exists(root) && DomainOf(name, tld) is { } domain)
                {
                    var (path, docroot) = Split(root);
                    yield return new FoundSite(source, domain, path, docroot);
                }
            }
        }

        foreach (var projects in new[] { "htdocs", "www" }.Select(name => Path.Combine(installation, name)).Where(Directory.Exists))
        {
            foreach (var project in Directory.GetDirectories(projects).Where(path => !Bundled.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)))
            {
                if (Plan.PublicDirectories(project).FirstOrDefault() is { } docroot && DomainOf(Path.GetFileName(project), tld) is { } domain)
                {
                    yield return new FoundSite(source, domain, project, docroot);
                }
            }
        }
    }

    private static IEnumerable<string> Configurations(string installation) =>
        new[] { Path.Combine(installation, "apache", "conf", "extra", "httpd-vhosts.conf") }.Where(File.Exists)
            .Concat(Files(Path.Combine(installation, "etc", "apache2", "sites-enabled"), "*.conf"))
            .Concat(Files(Path.Combine(installation, "bin", "apache"), "httpd-vhosts.conf", SearchOption.AllDirectories));

    private static string[] Files(string directory, string pattern, SearchOption option = SearchOption.TopDirectoryOnly) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory, pattern, option) : [];

    /** <summary>Reads names and directories of virtual hosts; commented lines and hosts without a name are left out.</summary> */
    public static List<(string Name, string Directory)> ParseVirtualHosts(string configuration)
    {
        var text = CommentPattern().Replace(configuration, "");
        var variables = VariablePattern().Matches(text).GroupBy(match => match.Groups[1].Value).ToDictionary(group => group.Key, group => group.Last().Groups[2].Value);
        string Value(Match match) => variables.Aggregate(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value, (value, item) => value.Replace($"${{{item.Key}}}", item.Value));
        return [.. HostPattern().Matches(text).Select(host => (Name: NamePattern().Match(host.Value), Root: RootPattern().Match(host.Value)))
            .Where(item => item.Name.Success && item.Root.Success).Select(item => (Value(item.Name), Value(item.Root))).Distinct()];
    }

    /** <summary>Separates a typical public directory from the project that contains it.</summary> */
    public static (string Path, string Docroot) Split(string root)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        var parent = Path.GetDirectoryName(root);
        var isProject = parent is not null && new[] { "composer.json", "artisan", "package.json", ".git", ".env" }.Any(name => Path.Exists(Path.Combine(parent, name)));
        return isProject && PublicNames.Contains(Path.GetFileName(root), StringComparer.OrdinalIgnoreCase) ? (parent!, Path.GetFileName(root)) : (root, ".");
    }

    /** <summary>Names without a dot receive the local ending; localhost belongs to no single site.</summary> */
    private static string? DomainOf(string name, string tld)
    {
        name = OtherCharacters().Replace(name.ToLowerInvariant().Split(':')[0], "-").Trim('-', '.');
        if (name is "" or "localhost")
        {
            return null;
        }

        try
        {
            return Validation.Domain(name.Contains('.') ? name : $"{name}.{tld}");
        }
        catch (VhostelException)
        {
            return null;
        }
    }

    private static string Normalise(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    [GeneratedRegex(@"^[ \t]*#.*$", RegexOptions.Multiline)]
    private static partial Regex CommentPattern();

    [GeneratedRegex(@"^[ \t]*define[ \t]+(\w+)[ \t]+""?([^""\r\n]+?)""?[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex VariablePattern();

    [GeneratedRegex(@"<VirtualHost\b.*?</VirtualHost>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"^[ \t]*ServerName[ \t]+(?:""([^""]+)""|(\S+))", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[ \t]*DocumentRoot[ \t]+(?:""([^""]+)""|(\S+))", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex RootPattern();

    [GeneratedRegex("[^a-z0-9.-]+")]
    private static partial Regex OtherCharacters();
}
