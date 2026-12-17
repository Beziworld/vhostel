using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Vhostel.Core;

/** <summary>Checks and allocates TCP ports. Foreign processes are only reported, never stopped.</summary> */
public static partial class Ports
{
    public static bool IsFree(string address, int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Parse(address), port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public static int Allocate(string address, int first, ISet<int> taken)
    {
        for (var port = first; port <= 65535; port++)
        {
            if (!taken.Contains(port) && IsFree(address, port))
            {
                taken.Add(port);
                return port;
            }
        }

        throw new VhostelException($"Brak wolnego portu od {first}.");
    }

    /** <summary>Selects the preferred port, then the fallback, and explains what occupies them.</summary> */
    public static int Choose(string address, int preferred, int fallback, Action<string> log)
    {
        if (IsFree(address, preferred))
        {
            return preferred;
        }

        if (IsFree(address, fallback))
        {
            log(Tr($"Port {preferred} zajmuje {Owner(preferred)}. Używam portu {fallback}."));
            return fallback;
        }

        throw new VhostelException($"Port {preferred} zajmuje {Owner(preferred)}, a port {fallback} zajmuje {Owner(fallback)}. Zmień porty w vhostel.yml.");
    }

    /** <summary>Tells whether a server accepts connections on the address, also when it listens on all of them.</summary> */
    public static bool IsReachable(string address, int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(listener => listener.Port == port && (listener.Address.ToString() == address || listener.Address.Equals(IPAddress.Any) || listener.Address.Equals(IPAddress.IPv6Any)));

    public static bool IsListening(string address, int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Contains(new IPEndPoint(IPAddress.Parse(address), port));

    /** <summary>Tells whether any client is connected to the given listener at this moment.</summary> */
    public static bool HasClients(string address, int port)
    {
        var listener = new IPEndPoint(IPAddress.Parse(address), port);
        return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
            .Any(connection => connection.State == TcpState.Established && connection.LocalEndPoint.Equals(listener));
    }

    public static async Task WaitUntilOpenAsync(string address, int port, TimeSpan timeout, Func<bool> alive, string name)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout && alive())
        {
            // Windows retries refused connections for about two seconds, so the listener table is inspected instead.
            if (IsListening(address, port))
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new VhostelException($"{name} nie wystartował na porcie {port}. Szczegóły są w katalogu logs.");
    }

    public static string Owner(int port)
    {
        const int listenersWithOwner = 3;
        const int rowSize = 24;
        var size = 0;
        _ = GetExtendedTcpTable(0, ref size, false, (int)AddressFamily.InterNetwork, listenersWithOwner, 0);
        // Additional room covers connections opened between the two calls.
        size += 4096;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, (int)AddressFamily.InterNetwork, listenersWithOwner, 0) == 0)
            {
                for (var index = 0; index < Marshal.ReadInt32(buffer); index++)
                {
                    var row = buffer + 4 + index * rowSize;
                    if ((ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(row, 8)) == port)
                    {
                        return Describe(Marshal.ReadInt32(row, 20));
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return Tr("system Windows lub nieznany program");
    }

    private static string Describe(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return $"{process.ProcessName} (PID {processId})";
        }
        catch (ArgumentException)
        {
            return $"PID {processId}";
        }
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable(nint table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
}
