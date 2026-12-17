using System.Text;

namespace Vhostel.Core;

/** <summary>Renders Apache configuration for sites that rely on .htaccess; nginx forwards their requests.</summary> */
public static class ApacheConfig
{
    /** <summary>nginx forwards every request to Apache.</summary> */
    public const string Server = "apache";

    /** <summary>nginx serves static files on its own and forwards the remaining requests to Apache.</summary> */
    public const string Hybrid = "nginx+apache";

    /** <summary>Accepted values of the server field of a site.</summary> */
    public static readonly string[] Servers = ["nginx", Server, Hybrid];

    /** <summary>Combines global settings with one virtual host per site.</summary> */
    public static string Main(Home home, Plan plan, FrontPorts front, FrontPorts ports, IReadOnlyDictionary<string, int[]> poolPorts, Certificates certificates)
    {
        var body = new StringBuilder();
        foreach (var pool in plan.ApacheSites.Select(site => site.Pool).DistinctBy(pool => pool.Key).Where(pool => poolPorts[pool.Key].Length > 1))
        {
            body.Append($"<Proxy \"balancer://{Balancer(pool)}\">\n    ProxySet lbmethod=bybusyness\n");
            foreach (var port in poolPorts[pool.Key])
            {
                body.Append($"    BalancerMember \"fcgi://{plan.Settings.Address}:{port}\" retry=0\n");
            }

            body.Append("</Proxy>\n\n");
        }

        foreach (var site in plan.ApacheSites)
        {
            var certificate = site.Site.Https ? certificates.Ensure([.. site.Site.Names]) : null;
            body.Append(Site(home, plan, site, front, ports, poolPorts[site.Pool.Key], certificate)).Append('\n');
        }

        var custom = Path.Combine(home.Root, "config", "apache", "httpd.conf");
        return NginxConfig.Render(home.LoadTemplate("httpd.conf.tpl"), new()
        {
            ["apache_dir"] = Validation.ConfigPath(Path.Combine(plan.Apache!.Directory, "Apache24")),
            ["address"] = plan.Settings.Address,
            ["http_port"] = ports.Http.ToString(),
            ["https_port"] = ports.Https.ToString(),
            ["logs"] = Validation.ConfigPath(home.Logs),
            ["run"] = Validation.ConfigPath(home.Run),
            ["user_http"] = File.Exists(custom) ? File.ReadAllText(custom) : "",
            ["sites"] = body.ToString(),
        });
    }

    public static string Site(Home home, Plan plan, SitePlan site, FrontPorts front, FrontPorts ports, int[] poolPorts, CertificateFiles? certificate)
    {
        // Requests to the site's own IP address arrive without encryption, so an HTTPS site needs both hosts.
        var plain = Host(home, plan, site, "http", front.Http, ports.Http, poolPorts, "");
        return certificate is null
            ? plain
            : plain + "\n" + Host(home, plan, site, "https", front.Https, ports.Https, poolPorts,
                $"    SSLEngine on\n    SSLCertificateFile \"{Validation.ConfigPath(certificate.Certificate)}\"\n    SSLCertificateKeyFile \"{Validation.ConfigPath(certificate.Key)}\"");
    }

    private static string Host(Home home, Plan plan, SitePlan site, string scheme, int publicPort, int port, int[] poolPorts, string ssl) =>
        NginxConfig.Render(home.LoadTemplate("apache-site.conf.tpl"), new()
        {
            ["address"] = plan.Settings.Address,
            ["port"] = port.ToString(),
            ["scheme"] = scheme,
            // Apache uses the public port in redirects that it creates itself.
            ["authority"] = $"{site.Site.Domain}:{publicPort}",
            ["aliases"] = string.Join('\n', site.Site.Aliases.Append(site.DirectAddress).Where(name => name != "").Select(name => $"    ServerAlias {name}")),
            ["domain"] = site.Site.Domain,
            ["root"] = Validation.ConfigPath(site.DocumentRoot),
            // The directory section takes a wildcard pattern, in which brackets have a special meaning.
            ["directory"] = Validation.ConfigPath(site.DocumentRoot).Replace("[", "[[]"),
            ["logs"] = Validation.ConfigPath(home.Logs),
            ["ssl"] = ssl,
            ["forbidden"] = NginxConfig.Forbidden(site.Site.Domain),
            ["upstream"] = poolPorts.Length > 1 ? $"balancer://{Balancer(site.Pool)}" : $"fcgi://{plan.Settings.Address}:{poolPorts[0]}",
            ["user"] = NginxConfig.Indent(site.Site.Apache),
        });

    private static string Balancer(Pool pool) => "vhostel-" + pool.Key;
}
