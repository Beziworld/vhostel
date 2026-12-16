using System.Text;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

public sealed record FrontPorts(int Http, int Https);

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
        }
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
        return Render(home.LoadTemplate("site.conf.tpl"), new()
        {
            ["redirect"] = redirect,
            ["listen"] = listen,
            ["names"] = names,
            ["domain"] = site.Site.Domain,
            ["root"] = Validation.ConfigPath(site.DocumentRoot),
            ["logs"] = Validation.ConfigPath(home.Logs),
            ["nginx_dir"] = Validation.ConfigPath(plan.Nginx.Directory),
            ["profile"] = Indent(site.Profile.Nginx),
            ["user"] = Indent(site.Site.Nginx),
            ["fallback"] = site.Profile.FrontController ? "/index.php?$args" : "=404",
            ["upstream"] = "vhostel_" + site.Pool.Key,
        });
    }

    /** <summary>Replaces placeholders in a single pass, so inserted values are never expanded again.</summary> */
    public static string Render(string template, Dictionary<string, string> values) =>
        Placeholder().Replace(template, match => values.TryGetValue(match.Groups[1].Value, out var value)
            ? value
            : throw new VhostelException($"Szablon używa nieznanego pola {match.Value}."));

    private static string Indent(string text) =>
        string.Join('\n', text.TrimEnd().Split('\n').Select(line => line == "" ? "" : "    " + line));

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex Placeholder();
}
