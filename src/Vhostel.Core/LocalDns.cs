using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;

namespace Vhostel.Core;

/**
 * <summary>
 * Answers names of the local domain, for example every name ending with .test. Windows sends only those names here,
 * because of a rule added once with administrator rights; all other names keep using the regular servers.
 * </summary>
 */
public sealed class LocalDns : IDisposable
{
    public const int Port = 53;

    /** <summary>Marks the rule, so that it can be recognised and removed.</summary> */
    private const string Comment = "Vhostel";
    private const string RulesKey = @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig";
    private const int HeaderSize = 12;
    private const ushort AddressType = 1;
    private const ushort InternetClass = 1;
    private const int TimeToLive = 5;

    private readonly Socket _socket;
    private readonly CancellationTokenSource _stop = new();

    public LocalDns(string address, string tld, int port = Port)
    {
        (Address, Tld) = (address, tld);
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
        try
        {
            _socket.Bind(new IPEndPoint(IPAddress.Parse(address), port));
        }
        catch (SocketException exception)
        {
            _socket.Dispose();
            throw new VhostelException($"Nie można uruchomić lokalnego DNS pod adresem {address}:{port}, bo port jest zajęty. Użyj wpisów w pliku hosts.", exception);
        }

        _ = Task.Run(ServeAsync);
    }

    public string Address { get; }

    public string Tld { get; }

    /** <summary>Tells whether Windows sends names of this domain to the given address.</summary> */
    public static bool IsRegistered(string address, string tld)
    {
        using var rules = Registry.LocalMachine.OpenSubKey(RulesKey);
        return rules?.GetSubKeyNames().Any(name =>
        {
            using var rule = rules.OpenSubKey(name);
            return rule?.GetValue("Name") is string[] spaces && spaces.Contains("." + tld) && rule.GetValue("GenericDNSServers") as string == address;
        }) == true;
    }

    /** <summary>Replaces rules of this program; requires administrator rights.</summary> */
    public static void Register(string address, string tld) =>
        Elevation.PowerShell($"{Removal}\nAdd-DnsClientNrptRule -Namespace {Elevation.Literal("." + tld)} -NameServers {Elevation.Literal(address)} -Comment {Elevation.Literal(Comment)} | Out-Null\nClear-DnsClientCache");

    public static void Unregister() => Elevation.PowerShell($"{Removal}\nClear-DnsClientCache");

    private static string Removal => $"Get-DnsClientNrptRule | Where-Object Comment -eq {Elevation.Literal(Comment)} | ForEach-Object {{ Remove-DnsClientNrptRule -Name $_.Name -Force }}";

    /** <summary>Builds the answer to one question; null means that the message should be ignored.</summary> */
    public static byte[]? Answer(ReadOnlySpan<byte> query, IPAddress address, string tld)
    {
        const int refused = 5;
        // Only standard queries with a single question are meaningful here.
        if (query.Length < HeaderSize + 5 || (query[2] & 0xF8) != 0 || BinaryPrimitives.ReadUInt16BigEndian(query[4..]) != 1)
        {
            return null;
        }

        var name = new StringBuilder();
        var position = HeaderSize;
        while (position < query.Length && query[position] is > 0 and < 64 and var length && position + length < query.Length)
        {
            name.Append('.').Append(Encoding.ASCII.GetString(query.Slice(position + 1, length)));
            position += length + 1;
        }

        if (position + 5 > query.Length || query[position] != 0)
        {
            return null;
        }

        var end = position + 5;
        var type = BinaryPrimitives.ReadUInt16BigEndian(query[(position + 1)..]);
        var known = name.ToString().EndsWith("." + tld, StringComparison.OrdinalIgnoreCase) && BinaryPrimitives.ReadUInt16BigEndian(query[(position + 3)..]) == InternetClass;

        // Other types, such as IPv6 addresses, receive an empty answer, which makes Windows use IPv4 at once.
        var hasAddress = known && type == AddressType;
        var response = new byte[end + (hasAddress ? 16 : 0)];
        query[..end].CopyTo(response);
        response[2] = (byte)(0x84 | (query[2] & 1));
        response[3] = (byte)(known ? 0x80 : 0x80 | refused);
        response.AsSpan(6, 6).Clear();
        if (hasAddress)
        {
            response[7] = 1;
            var record = response.AsSpan(end);
            BinaryPrimitives.WriteUInt16BigEndian(record, 0xC000 | HeaderSize);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], AddressType);
            BinaryPrimitives.WriteUInt16BigEndian(record[4..], InternetClass);
            BinaryPrimitives.WriteUInt32BigEndian(record[6..], TimeToLive);
            BinaryPrimitives.WriteUInt16BigEndian(record[10..], 4);
            address.GetAddressBytes().CopyTo(record[12..]);
        }

        return response;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _socket.Dispose();
    }

    private async Task ServeAsync()
    {
        const int ignoreResets = unchecked((int)0x9800000C);
        // Without this option a client that closed its socket early makes the next receive fail.
        _socket.IOControl(ignoreResets, new byte[4], null);
        var address = IPAddress.Parse(Address);
        var buffer = new byte[1500];
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var received = await _socket.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), _stop.Token);
                if (Answer(buffer.AsSpan(0, received.ReceivedBytes), address, Tld) is { } response)
                {
                    await _socket.SendToAsync(response, received.RemoteEndPoint, _stop.Token);
                }
            }
            catch (SocketException)
            {
                // A single client that went away must not stop the server.
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
        }
    }
}
