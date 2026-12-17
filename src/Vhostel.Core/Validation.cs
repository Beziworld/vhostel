using System.Net;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/**
 * <summary>
 * Guards every value that ends up in generated configuration or in the system hosts file.
 * Domain names are restricted to host name characters, so they cannot inject directives.
 * </summary>
 */
public static partial class Validation
{
    /** <summary>Endings that never belong to real addresses; .localhost is missing, because browsers always direct it to 127.0.0.1.</summary> */
    public static readonly string[] LocalTlds = ["test", "local", "lan", "internal"];

    public static string Domain(string domain)
    {
        if (domain.Length > 253 || !DomainPattern().IsMatch(domain))
        {
            throw new VhostelException($"Nieprawidłowa domena: \"{domain}\". Użyj małych liter, cyfr, kropek i myślników, np. sklep.test.");
        }

        return domain;
    }

    public static void Settings(Settings settings)
    {
        LoopbackAddress(settings.Address);
        if (settings.Language != "" && !Codes.Contains(settings.Language))
        {
            throw new VhostelException($"Nieznany język {settings.Language}. Dostępne: {string.Join(", ", Codes)}");
        }

        if (!McpServer.Levels.Contains(settings.Mcp))
        {
            throw new VhostelException($"Nieznana wartość mcp: {settings.Mcp}. Dostępne: {string.Join(", ", McpServer.Levels)}");
        }

        if (settings.PhpIdleMinutes is < 0 or > 1440)
        {
            throw new VhostelException("phpIdleMinutes musi mieścić się w zakresie 0-1440.");
        }

        Domain("a." + settings.Tld);
        int[] ports = [settings.HttpPort, settings.HttpsPort, settings.FallbackHttpPort, settings.FallbackHttpsPort, settings.FirstPoolPort];
        int[] own = [.. new[] { settings.HttpPort, settings.HttpsPort, settings.PhpMyAdminPort, settings.AdminerPort }.Where(port => port != 0)];
        if (settings.PhpMyAdminPort is < 0 or > 65535 || settings.AdminerPort is < 0 or > 65535 || own.Distinct().Count() != own.Length)
        {
            throw new VhostelException("Porty HTTP, HTTPS, phpMyAdmina i Adminera muszą być różne i mieścić się w zakresie 1-65535.");
        }

        if (ports.Any(port => port is < 1 or > 65535) || settings.Workers is < 1 or > 64)
        {
            throw new VhostelException("Porty muszą mieścić się w zakresie 1-65535, a workers w zakresie 1-64.");
        }
    }

    /** <summary>Keeps every listener invisible to the network.</summary> */
    private static void LoopbackAddress(string text)
    {
        if (!IPAddress.TryParse(text, out var address) || !IPAddress.IsLoopback(address)
            || address.ToString() != text || address.GetAddressBytes().Length != 4)
        {
            throw new VhostelException("Pole address musi być adresem IPv4 z zakresu 127.0.0.0/8.");
        }
    }

    public static string ServiceName(string name) => ServiceNamePattern().IsMatch(name) && name != "web"
        ? name
        : throw new VhostelException($"Nieprawidłowa nazwa usługi: \"{name}\". Użyj małych liter, cyfr i myślników.");

    public static void Service(ServiceConfig service)
    {
        ServiceName(service.Name);
        if (service.Address != "")
        {
            LoopbackAddress(service.Address);
        }

        if (service.Component == "" || service.Port is < 0 or > 65535 || service.WebPort is < 0 or > 65535)
        {
            throw new VhostelException($"Usługa {service.Name}: wymagane jest pole component, a porty muszą mieścić się w zakresie 1-65535.");
        }
    }

    public static void Site(SiteConfig site, string origin)
    {
        foreach (var name in site.Names)
        {
            Domain(name);
        }

        if (site.UsesProxy)
        {
            ProxyTarget.Parse(site.Proxy);
            if (site.UsesCommand || site.Processes.Count > 0)
            {
                throw new VhostelException($"{origin}: pole proxy wyklucza pola command i processes.");
            }

            return;
        }

        if (!Path.IsPathFullyQualified(site.Path))
        {
            throw new VhostelException($"{origin}: pole path musi być pełną ścieżką.");
        }

        if (site.Isolate && site.Allow.Prepend(site.Path).FirstOrDefault(path => !Path.IsPathFullyQualified(path) || path.Contains(';')) is { } entry)
        {
            throw new VhostelException($"{origin}: izolacja wymaga pełnych ścieżek bez średnika: {entry}");
        }

        if (site.Server != "" && !ApacheConfig.Servers.Contains(site.Server))
        {
            throw new VhostelException($"{origin}: nieznany serwer {site.Server}. Dostępne: {string.Join(", ", ApacheConfig.Servers)}");
        }

        ConfigPath(site.Path);
        ConfigPath(site.Docroot);
        if (site.Workers is < 0 or > 64)
        {
            throw new VhostelException($"{origin}: workers musi mieścić się w zakresie 1-64.");
        }

        if (site.Port is < 0 or > 65535 || site.Command.AsSpan().ContainsAny('\r', '\n'))
        {
            throw new VhostelException($"{origin}: command musi mieścić się w jednym wierszu, a port w zakresie 0-65535.");
        }

        if (AppServer.Profiles.Contains(site.Profile) && !site.UsesCommand)
        {
            throw new VhostelException($"{origin}: profil {site.Profile} wymaga pola command, np. npm run dev.");
        }

        if (site.UsesCommand && site.Processes.ContainsKey(AppServer.ProcessName))
        {
            throw new VhostelException($"{origin}: nazwa procesu {AppServer.ProcessName} jest zajęta przez polecenie z pola command.");
        }

        foreach (var (name, process) in site.Processes)
        {
            if (!ProcessNamePattern().IsMatch(name) || string.IsNullOrWhiteSpace(process.Command) || process.Copies is < 1 or > 32)
            {
                throw new VhostelException($"{origin}: proces \"{name}\" wymaga prostej nazwy, pola command i copies w zakresie 1-32.");
            }
        }
    }

    /** <summary>Rejects characters that nginx cannot represent inside a quoted path.</summary> */
    public static string ConfigPath(string path)
    {
        if (path.IndexOfAny(['"', '$', '\r', '\n']) >= 0)
        {
            throw new VhostelException($"Ścieżka zawiera znak nieobsługiwany przez nginx ($ lub cudzysłów): {path}");
        }

        return path.Replace('\\', '/');
    }

    [GeneratedRegex(@"\A[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+\z")]
    private static partial Regex DomainPattern();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,40}\z")]
    private static partial Regex ServiceNamePattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\z")]
    private static partial Regex ProcessNamePattern();
}
