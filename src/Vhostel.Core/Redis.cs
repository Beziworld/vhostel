using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace Vhostel.Core;

/** <summary>One key of a Redis database; Ttl is -1 when the key never expires.</summary> */
public sealed record RedisKey(string Name, string Type, long Ttl);

/** <summary>State of a Redis server shown in the management window.</summary> */
public sealed record RedisStatus(string Version, long UsedMemory, long MaxMemory, long Clients, long UptimeSeconds);

/** <summary>Minimal client of the Redis protocol, sufficient for browsing and clearing local servers.</summary> */
public static class Redis
{
    private const int KeyLimit = 200;
    private const int TimeoutSeconds = 5;

    public static async Task<RedisStatus> StatusAsync(Endpoint server)
    {
        var info = Fields((await SendAsync(server, ["INFO"]))[0]);
        long Number(string key) => long.TryParse(info.GetValueOrDefault(key), CultureInfo.InvariantCulture, out var value) ? value : 0;
        return new RedisStatus(info.GetValueOrDefault("redis_version", ""), Number("used_memory"), Number("maxmemory"), Number("connected_clients"), Number("uptime_in_seconds"));
    }

    /** <summary>Lists databases that contain keys, always including database 0.</summary> */
    public static async Task<List<DatabaseInfo>> DatabasesAsync(Endpoint server)
    {
        var info = Fields((await SendAsync(server, ["INFO", "keyspace"]))[0]);
        var found = info.Where(item => item.Key.StartsWith("db", StringComparison.Ordinal))
            .ToDictionary(item => int.Parse(item.Key[2..], CultureInfo.InvariantCulture), item => long.Parse(item.Value.Split(',')[0].Split('=')[1], CultureInfo.InvariantCulture));
        found.TryAdd(0, 0);
        return [.. found.OrderBy(item => item.Key).Select(item => new DatabaseInfo(item.Key.ToString(CultureInfo.InvariantCulture), 0, item.Value))];
    }

    /** <summary>Returns a limited number of keys that match a pattern such as cache:*.</summary> */
    public static async Task<List<RedisKey>> KeysAsync(Endpoint server, string database, string pattern)
    {
        await using var connection = await Connection.OpenAsync(server, database);
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var cursor = "0";
        do
        {
            var page = (object?[])(await connection.CallAsync("SCAN", cursor, "MATCH", pattern == "" ? "*" : pattern, "COUNT", "500"))!;
            cursor = (string)page[0]!;
            names.UnionWith(((object?[])page[1]!).Cast<string>());
        }
        while (cursor != "0" && names.Count < KeyLimit);

        var keys = new List<RedisKey>();
        foreach (var name in names.Take(KeyLimit))
        {
            keys.Add(new RedisKey(name, (string)(await connection.CallAsync("TYPE", name))!, (long)(await connection.CallAsync("TTL", name))!));
        }

        return keys;
    }

    public static Task RemoveKeyAsync(Endpoint server, string database, string key) => SendAsync(server, database, ["DEL", key]);

    public static Task ClearAsync(Endpoint server, string database) => SendAsync(server, database, ["FLUSHDB"]);

    private static Task<string[]> SendAsync(Endpoint server, string[] command) => SendAsync(server, "0", command);

    private static async Task<string[]> SendAsync(Endpoint server, string database, string[] command)
    {
        await using var connection = await Connection.OpenAsync(server, database);
        return [(await connection.CallAsync(command))?.ToString() ?? ""];
    }

    private static Dictionary<string, string> Fields(string info) => info.Split("\r\n")
        .Select(line => line.Split(':', 2)).Where(parts => parts.Length == 2).ToDictionary(parts => parts[0], parts => parts[1]);

    private sealed class Connection : IAsyncDisposable
    {
        private readonly TcpClient _client = new();
        private readonly CancellationTokenSource _limit = new(TimeSpan.FromSeconds(TimeoutSeconds));
        private Stream _stream = Stream.Null;

        public static async Task<Connection> OpenAsync(Endpoint server, string database)
        {
            var connection = new Connection();
            try
            {
                await connection._client.ConnectAsync(server.Address, server.Port, connection._limit.Token);
                connection._stream = new BufferedStream(connection._client.GetStream());
                if (server.Password != "")
                {
                    await connection.CallAsync("AUTH", server.Password);
                }

                await connection.CallAsync("SELECT", database);
                return connection;
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                await connection.DisposeAsync();
                throw new VhostelException($"Usługa {server.Name} nie działa. Uruchom ją i spróbuj ponownie.", exception);
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        public async Task<object?> CallAsync(params string[] command)
        {
            var request = new StringBuilder($"*{command.Length}\r\n");
            foreach (var part in command)
            {
                request.Append($"${Encoding.UTF8.GetByteCount(part)}\r\n{part}\r\n");
            }

            await _stream.WriteAsync(Encoding.UTF8.GetBytes(request.ToString()), _limit.Token);
            await _stream.FlushAsync(_limit.Token);
            return await ReadAsync();
        }

        private async Task<object?> ReadAsync()
        {
            var line = await LineAsync();
            var rest = line[1..];
            switch (line[0])
            {
                case '+':
                    return rest;
                case '-':
                    throw new VhostelException($"Redis zgłosił błąd: {rest}");
                case ':':
                    return long.Parse(rest, CultureInfo.InvariantCulture);
                case '$' when rest == "-1":
                    return null;
                case '$':
                    var data = new byte[int.Parse(rest, CultureInfo.InvariantCulture) + 2];
                    await _stream.ReadExactlyAsync(data, _limit.Token);
                    return Encoding.UTF8.GetString(data, 0, data.Length - 2);
                case '*':
                    var items = new object?[int.Parse(rest, CultureInfo.InvariantCulture)];
                    for (var index = 0; index < items.Length; index++)
                    {
                        items[index] = await ReadAsync();
                    }

                    return items;
                default:
                    throw new VhostelException($"Redis zgłosił błąd: {line}");
            }
        }

        private async Task<string> LineAsync()
        {
            var bytes = new List<byte>();
            var single = new byte[1];
            while (bytes is not [.., (byte)'\r', (byte)'\n'])
            {
                await _stream.ReadExactlyAsync(single, _limit.Token);
                bytes.Add(single[0]);
            }

            return Encoding.UTF8.GetString([.. bytes[..^2]]);
        }

        public async ValueTask DisposeAsync()
        {
            await _stream.DisposeAsync();
            _client.Dispose();
            _limit.Dispose();
        }
    }
}
