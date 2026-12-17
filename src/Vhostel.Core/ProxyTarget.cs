using System.Net;
using System.Net.Sockets;

namespace Vhostel.Core;

/** <summary>Server that already runs elsewhere, for example in a container, and receives the traffic of a site.</summary> */
public sealed record ProxyTarget(string Scheme, string Host, int Port)
{
    /** <summary>Identifier shown in place of an application profile.</summary> */
    public const string Profile = "proxy";

    public override string ToString() => $"{Scheme}://{Authority}";

    /** <summary>Host with the port, which is omitted when it is the standard one.</summary> */
    public string Authority => (Host.Contains(':') ? $"[{Host}]" : Host) + (Port == (Scheme == "https" ? 443 : 80) ? "" : $":{Port}");

    /**
     * <summary>
     * Local programs receive the domain of the site, so that links they generate stay correct. A server with
     * a name of its own selects the content by that name and would not recognise the local domain.
     * </summary>
     */
    public bool KeepsDomain => IPAddress.TryParse(Host, out _) || Host == "localhost";

    /** <summary>Accepts a port, a host with a port, or a complete address without a path.</summary> */
    public static ProxyTarget Parse(string text)
    {
        var address = text.Trim();
        if (address != "" && address.All(char.IsAsciiDigit))
        {
            address = $"{AppServer.Address}:{address}";
        }

        if (!address.Contains("://"))
        {
            address = "http://" + address;
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Port < 1
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || uri.PathAndQuery != "/" || uri.Fragment != "" || uri.UserInfo != "")
        {
            throw new VhostelException($"Nieprawidłowy adres docelowy \"{text}\". Podaj port albo adres bez ścieżki, np. 3000 lub http://127.0.0.1:3000.");
        }

        return new ProxyTarget(uri.Scheme, uri.IdnHost, uri.Port);
    }

    /** <summary>Refuses a target that would stop nginx from starting or send requests back to Vhostel.</summary> */
    public void Verify(Settings settings, SiteConfig site)
    {
        IPAddress[] addresses;
        try
        {
            addresses = Dns.GetHostAddresses(Host);
        }
        catch (SocketException)
        {
            throw new VhostelException($"Nie znaleziono serwera {Host}. Sprawdź adres docelowy i połączenie z siecią.");
        }

        var own = Port == settings.HttpPort || Port == settings.HttpsPort;
        if (site.Names.Contains(Host, StringComparer.OrdinalIgnoreCase) || (own && addresses.Any(address => address.ToString() == settings.Address)))
        {
            throw new VhostelException($"Adres {this} prowadzi z powrotem do Vhostela. Podaj adres programu, który ma obsłużyć stronę.");
        }
    }
}
