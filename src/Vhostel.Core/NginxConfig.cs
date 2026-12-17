using System.Text;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

public sealed record FrontPorts(int Http, int Https)
{
    /** <summary>Identifies a published configuration, so that the moment it takes effect can be recognised.</summary> */
    public string Generation { get; init; } = "";

    /** <summary>Port of the entry point used by the public tunnel; meaningful only while a site is shared.</summary> */
    public int Share { get; init; }

    /** <summary>Additional ports of web panels by their domains.</summary> */
    public IReadOnlyDictionary<string, int> Panels { get; init; } = new Dictionary<string, int>();

    /** <summary>Ports on which Apache accepts requests forwarded by nginx.</summary> */
    public (int Http, int Https) Apache { get; init; }
}

/** <summary>Renders nginx configuration from templates that the user may replace.</summary> */
public static partial class NginxConfig
{
    /** <summary>Writes nginx.conf together with one file per site into the given directory.</summary> */
    public static void Write(Home home, Plan plan, FrontPorts ports, IReadOnlyDictionary<string, int[]> poolPorts, Certificates certificates, string target)
    {
        var sites = Directory.CreateDirectory(Path.Combine(target, "sites")).FullName;
        File.WriteAllText(Path.Combine(target, "nginx.conf"), Main(home, plan, ports, poolPorts));
        foreach (var site in plan.Sites)
        {
            var certificate = site.Site.Https ? certificates.Ensure([.. site.Site.Names]) : null;
            File.WriteAllText(Path.Combine(sites, site.Site.Domain + ".conf"), Site(home, plan, site, ports, certificate));
            if (site.Site.Domain == plan.Shared)
            {
                File.WriteAllText(Path.Combine(sites, "share.conf"), Share(home, plan, site.Site, ports));
            }
        }
    }

    /** <summary>Renders the entry point of the public tunnel for one site.</summary> */
    public static string Share(Home home, Plan plan, SiteConfig site, FrontPorts ports)
    {
        var origin = new Uri(Engine.Url(site, ports));
        return Render(home.LoadTemplate("share.conf.tpl"), new()
        {
            ["address"] = plan.Settings.Address,
            ["port"] = ports.Share.ToString(),
            ["logs"] = Validation.ConfigPath(home.Logs),
            ["domain"] = site.Domain,
            ["scheme"] = origin.Scheme,
            ["site_port"] = origin.Port.ToString(),
            ["authority"] = origin.Authority,
            ["origin"] = origin.GetLeftPart(UriPartial.Authority),
        });
    }

    public static string Main(Home home, Plan plan, FrontPorts ports, IReadOnlyDictionary<string, int[]> poolPorts)
    {
        var body = new StringBuilder();
        foreach (var pool in plan.Pools)
        {
            body.Append($"    upstream vhostel_{pool.Key} {{\n        least_conn;\n");
            foreach (var port in poolPorts[pool.Key])
            {
                // Failure marking is disabled because the supervisor restarts a worker faster than the penalty expires.
                body.Append($"        server {plan.Settings.Address}:{port} max_fails=0;\n");
            }

            body.Append("    }\n");
        }

        body.Append("    include sites/*.conf;");
        var custom = Path.Combine(home.NginxConfig, "http.conf");
        return Render(home.LoadTemplate("nginx.conf.tpl"), new()
        {
            ["logs"] = Validation.ConfigPath(home.Logs),
            ["run"] = Validation.ConfigPath(home.Run),
            ["nginx_dir"] = Validation.ConfigPath(plan.Nginx.Directory),
            ["address"] = plan.Settings.Address,
            ["http_port"] = ports.Http.ToString(),
            ["https_port"] = ports.Https.ToString(),
            ["generation"] = ports.Generation,
            ["user_http"] = File.Exists(custom) ? File.ReadAllText(custom) : "",
            ["sites"] = body.ToString(),
        });
    }

    public static string Site(Home home, Plan plan, SitePlan site, FrontPorts ports, CertificateFiles? certificate)
    {
        var address = plan.Settings.Address;
        var names = string.Join(' ', site.Site.Names);
        var listen = $"    listen {address}:{ports.Http};";
        var redirect = "";
        if (certificate is not null)
        {
            var port = ports.Https == 443 ? "" : $":{ports.Https}";
            redirect = $"server {{\n    listen {address}:{ports.Http};\n    server_name {names};\n    return 301 https://$host{port}$request_uri;\n}}\n";
            listen = $"    listen {address}:{ports.Https} ssl;\n"
                + (RuntimeStore.ParseVersion(plan.Nginx.Version) >= new Version(1, 25, 1) ? "    http2 on;\n" : "")
                + $"    ssl_certificate \"{Validation.ConfigPath(certificate.Certificate)}\";\n"
                + $"    ssl_certificate_key \"{Validation.ConfigPath(certificate.Key)}\";";
        }

        listen += $"\n    listen {site.DirectAddress}:{ports.Http};";
        if (ports.Panels.TryGetValue(site.Site.Domain, out var own))
        {
            listen += $"\n    listen {address}:{own};";
        }

        var user = site.Site.Nginx;
        if (site.Site.Domain == plan.Shared)
        {
            // Visitors from the internet must not look like the local user, whom many applications trust.
            user = $"set_real_ip_from 127.0.0.0/8;\nreal_ip_header X-Forwarded-For;\n{user}";
        }

        if (site.Site.UsesProxy)
        {
            var target = ProxyTarget.Parse(site.Site.Proxy);
            return Render(home.LoadTemplate("site-proxy.conf.tpl"), new()
            {
                ["redirect"] = redirect,
                ["listen"] = listen,
                ["names"] = names,
                ["domain"] = site.Site.Domain,
                ["logs"] = Validation.ConfigPath(home.Logs),
                ["user"] = Indent(user),
                ["target"] = target.ToString(),
                ["host"] = target.KeepsDomain ? "$http_host" : target.Authority,
                ["message"] = Page(site.Site.Domain, Tr("Vhostel działa, ale program pod adresem docelowym tej strony nie odpowiada. Uruchom go, na przykład jego kontener, i odśwież stronę.")),
            });
        }

        if (site.Site.UsesCommand)
        {
            return Render(home.LoadTemplate("site-app.conf.tpl"), new()
            {
                ["redirect"] = redirect,
                ["listen"] = listen,
                ["names"] = names,
                ["domain"] = site.Site.Domain,
                ["logs"] = Validation.ConfigPath(home.Logs),
                ["user"] = Indent(user),
                ["address"] = AppServer.Address,
                ["port"] = site.AppPort.ToString(),
                ["message"] = Page(site.Site.Domain, Tr("Serwer tej strony jeszcze nie odpowiada. Odśwież za chwilę, a jeśli to nie pomoże, sprawdź jego dziennik w Vhostelu.")),
            });
        }

        if (site.Site.UsesApache)
        {
            return Render(home.LoadTemplate("site-apache.conf.tpl"), new()
            {
                ["redirect"] = redirect,
                ["listen"] = listen,
                ["names"] = names,
                ["domain"] = site.Site.Domain,
                ["logs"] = Validation.ConfigPath(home.Logs),
                ["user"] = Indent(user),
                ["static"] = site.Site.Server == ApacheConfig.Hybrid && site.Site.Domain != plan.Shared ? Indent(StaticFiles(site.DocumentRoot)) : "",
                ["address"] = address,
                ["http_port"] = ports.Apache.Http.ToString(),
                ["https_port"] = ports.Apache.Https.ToString(),
            });
        }

        return Render(home.LoadTemplate("site.conf.tpl"), new()
        {
            ["redirect"] = redirect,
            ["listen"] = listen,
            ["names"] = names,
            ["domain"] = site.Site.Domain,
            ["root"] = Validation.ConfigPath(site.DocumentRoot),
            ["logs"] = Validation.ConfigPath(home.Logs),
            ["nginx_dir"] = Validation.ConfigPath(plan.Nginx.Directory),
            ["forbidden"] = Forbidden(site.Site.Domain),
            ["profile"] = Indent(site.Profile.Nginx),
            ["user"] = Indent(user),
            ["fallback"] = site.Profile.Fallback != "" ? site.Profile.Fallback : site.Profile.FrontController ? "/index.php?$args" : "=404",
            ["upstream"] = "vhostel_" + site.Pool.Key,
        });
    }

    /**
     * <summary>
     * Files missing on disk go to Apache, because rewrite rules may generate them. Types that projects
     * protect by .htaccess, such as JSON or PDF, are left to Apache; a shared site uses it for everything.
     * </summary>
     */
    private static string StaticFiles(string root) =>
        $$"""
        location ~* \.(?:css|js|mjs|png|jpe?g|gif|webp|avif|svg|ico|bmp|woff2?|ttf|otf|eot|mp[34]|webm|ogg|wav)$ {
            root "{{Validation.ConfigPath(root)}}";
            try_files $uri @apache;
        }

        location @apache {
            proxy_pass $apache;
        }
        """.ReplaceLineEndings("\n");

    /** <summary>Explains the most common reason for refusing a directory; the path stays hidden, because the site may be shared.</summary> */
    public static string Forbidden(string domain) =>
        Page(domain, Tr("Strona działa, ale nie ma czego pokazać (403). W jej katalogu brakuje pliku o nazwie dokładnie index.html lub index.php albo dostęp blokują reguły .htaccess. Sprawdź nazwę pliku lub wybierz inny root folder w Vhostelu."));

    /** <summary>Small page for a quoted value in the configuration, hence the apostrophes.</summary> */
    private static string Page(string title, string message)
    {
        // Apache announces another encoding for such texts, hence the numeric entities.
        var text = string.Concat(message.Select(character => character < 128 ? character.ToString() : $"&#{(int)character};"));
        return $"<!doctype html><title>{title}</title><p style='font:18px system-ui;max-width:36em;margin:15vh auto'>{text}</p>";
    }

    /** <summary>Replaces placeholders in a single pass, so inserted values are never expanded again.</summary> */
    public static string Render(string template, Dictionary<string, string> values) =>
        Placeholder().Replace(template, match => values.TryGetValue(match.Groups[1].Value, out var value)
            ? value
            : throw new VhostelException($"Szablon używa nieznanego pola {match.Value}."));

    public static string Indent(string text) =>
        string.Join('\n', text.TrimEnd().Split('\n').Select(line => line == "" ? "" : "    " + line));

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex Placeholder();
}
