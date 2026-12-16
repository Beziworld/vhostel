using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>A database of a running server. Items are tables, or keys in Redis.</summary> */
public sealed record DatabaseInfo(string Name, long Bytes, long Items);

/** <summary>Manages databases through the client program shipped with every server.</summary> */
public static partial class Databases
{
    private const int TimeoutSeconds = 30;

    private const string MySqlList = """
        SELECT s.schema_name, COALESCE(SUM(t.data_length + t.index_length), 0), COUNT(t.table_name)
        FROM information_schema.schemata s LEFT JOIN information_schema.tables t ON t.table_schema = s.schema_name
        WHERE s.schema_name NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema')
        GROUP BY s.schema_name ORDER BY s.schema_name
        """;

    private const string PostgresList = "SELECT datname, pg_database_size(datname), 0 FROM pg_database WHERE NOT datistemplate AND datname <> 'postgres' ORDER BY datname";

    public static Endpoint Running(Home home, string service) =>
        Services.Endpoints(home).FirstOrDefault(endpoint => endpoint.Name == service) is { } endpoint && Ports.IsListening(endpoint.Address, endpoint.Port)
            ? endpoint
            : throw new VhostelException($"Usługa {service} nie działa. Uruchom ją i spróbuj ponownie.");

    public static async Task<List<DatabaseInfo>> ListAsync(Home home, Endpoint server)
    {
        if (server.Scheme == "redis")
        {
            return await Redis.DatabasesAsync(server);
        }

        var output = await QueryAsync(home, server, server.Scheme == "postgres" ? PostgresList : MySqlList);
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\t')).Select(cells =>
            new DatabaseInfo(cells[0], long.Parse(cells[1], CultureInfo.InvariantCulture), long.Parse(cells[2], CultureInfo.InvariantCulture)))];
    }

    public static Task CreateAsync(Home home, Endpoint server, string name) =>
        QueryAsync(home, server, $"CREATE DATABASE {Quote(server, name)}" + (server.Scheme == "mysql" ? " CHARACTER SET utf8mb4" : " ENCODING 'UTF8'"));

    /** <summary>Deletes a database with its data; in Redis the numbered database is emptied.</summary> */
    public static async Task DropAsync(Home home, Endpoint server, string name)
    {
        if (server.Scheme == "redis")
        {
            await Redis.ClearAsync(server, name);
            return;
        }

        await QueryAsync(home, server, $"DROP DATABASE {Quote(server, name)}");
    }

    /** <summary>Suggests a database name for a site, for example shop_test for shop.test.</summary> */
    public static string Suggest(string domain) => NotAllowed().Replace(domain, "_");

    private static string Quote(Endpoint server, string name)
    {
        if (!Name().IsMatch(name))
        {
            throw new VhostelException($"Nieprawidłowa nazwa bazy: \"{name}\". Użyj liter, cyfr, podkreśleń i myślników, najwyżej 63 znaków.");
        }

        return server.Scheme == "mysql" ? $"`{name}`" : $"\"{name}\"";
    }

    private static async Task<string> QueryAsync(Home home, Endpoint server, string sql)
    {
        var (files, arguments, password) = server.Scheme switch
        {
            "mysql" => (new[] { "mariadb.exe", "mysql.exe" }, new[] { "--no-defaults", "-h", server.Address, "-P", server.Port.ToString(), "-u", "root", "--batch", "--skip-column-names", "-e", sql }, "MYSQL_PWD"),
            "postgres" => (["psql.exe"], ["-X", "-w", "-h", server.Address, "-p", server.Port.ToString(), "-U", "postgres", "-d", "postgres", "-q", "-A", "-t", "-F", "\t", "-v", "ON_ERROR_STOP=1", "-c", sql], "PGPASSWORD"),
            _ => throw new VhostelException($"Usługa {server.Name} nie pozwala zarządzać bazami z tego miejsca."),
        };
        var directory = Path.Combine(new RuntimeStore(home).Resolve(server.Component, server.Version).Directory, "bin");
        var client = files.Select(file => Path.Combine(directory, file)).FirstOrDefault(File.Exists)
            ?? throw new VhostelException($"W katalogu {directory} nie ma pliku {files[^1]}.");
        var start = new ProcessStartInfo(client, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (server.Password != "")
        {
            start.Environment[password] = server.Password;
        }

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds));
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        var errors = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode == 0 ? await output : throw new VhostelException($"Serwer {server.Name} zgłosił błąd: {(await errors).Trim()}");
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw new VhostelException($"Program {client} nie odpowiedział w ciągu {TimeoutSeconds} sekund.");
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_-]{0,62}\z")]
    private static partial Regex Name();

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex NotAllowed();
}
