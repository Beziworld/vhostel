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
    private static readonly TimeSpan QueryLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TransferLimit = TimeSpan.FromHours(2);

    private const string MySqlList = """
        SELECT s.schema_name, COALESCE(SUM(t.data_length + t.index_length), 0), COUNT(t.table_name)
        FROM information_schema.schemata s LEFT JOIN information_schema.tables t ON t.table_schema = s.schema_name
        WHERE s.schema_name NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema', 'phpmyadmin')
        GROUP BY s.schema_name ORDER BY s.schema_name
        """;

    private const string PostgresList = "SELECT datname, pg_database_size(datname), 0 FROM pg_database WHERE NOT datistemplate AND datname <> 'postgres' ORDER BY datname";

    /** <summary>Always present in PostgreSQL; it is listed only for a move, because projects rarely use it.</summary> */
    private const string AdministrativeDatabase = "postgres";

    private const string PostgresTables = """
        SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f') AND n.nspname <> 'information_schema' AND n.nspname !~ '^pg_'
        """;

    /** <summary>Everything that has to survive a move to another server, with exact numbers of tables.</summary> */
    public static async Task<List<DatabaseInfo>> InventoryAsync(Home home, Endpoint server)
    {
        var databases = await ListAsync(home, server);
        if (server.Scheme != "postgres")
        {
            return databases;
        }

        var result = new List<DatabaseInfo>();
        foreach (var database in databases.Append(new DatabaseInfo(AdministrativeDatabase, 0, 0)))
        {
            var items = long.Parse((await QueryAsync(home, server, PostgresTables, database.Name)).Trim(), CultureInfo.InvariantCulture);
            if (items > 0 || database.Name != AdministrativeDatabase)
            {
                result.Add(database with { Items = items });
            }
        }

        return result;
    }

    /** <summary>Finds a database under the name used by the server; MySQL for Windows ignores the case of letters.</summary> */
    public static async Task<DatabaseInfo?> FindAsync(Home home, Endpoint server, string name) =>
        server.Scheme == "postgres" && name == AdministrativeDatabase ? new DatabaseInfo(name, 0, 0)
            : (await ListAsync(home, server)).Find(item => item.Name.Equals(name, server.Scheme == "mysql" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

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

        // PostgreSQL refuses to delete a database while the site keeps a connection open.
        await QueryAsync(home, server, $"DROP DATABASE {Quote(server, name)}" + (server.Scheme == "postgres" ? " WITH (FORCE)" : ""));
    }

    /** <summary>Suggests a database name for a site, for example shop_test for shop.test.</summary> */
    public static string Suggest(string domain) => NotAllowed().Replace(domain, "_");

    /** <summary>Rejects names that could act as an option, a path or SQL.</summary> */
    public static void RequireName(string name)
    {
        if (!Name().IsMatch(name))
        {
            throw new VhostelException($"Nieprawidłowa nazwa bazy: \"{name}\". Użyj liter, cyfr, podkreśleń i myślników, najwyżej 63 znaków.");
        }
    }

    private static string Quote(Endpoint server, string name)
    {
        RequireName(name);
        return server.Scheme == "mysql" ? $"`{name}`" : $"\"{name}\"";
    }

    /** <summary>Writes the structure and data of a database as SQL.</summary> */
    public static Task DumpAsync(Home home, Endpoint server, string database, Stream output)
    {
        RequireName(database);
        return server.Scheme switch
        {
            "mysql" => RunAsync(home, server, ["mariadb-dump.exe", "mysqldump.exe"],
                ["--single-transaction", "--quick", "--routines", "--triggers", "--events", "--hex-blob", "--no-tablespaces", "--default-character-set=utf8mb4", database], null, output, TransferLimit),
            "postgres" => RunAsync(home, server, ["pg_dump.exe"], ["--no-owner", "--no-privileges", "--encoding=UTF8", database], null, output, TransferLimit),
            _ => throw Unsupported(server),
        };
    }

    /** <summary>Executes SQL against a database. The file has full rights to the server, so it must come from a trusted source.</summary> */
    public static async Task LoadAsync(Home home, Endpoint server, string database, Stream input)
    {
        RequireName(database);
        await (server.Scheme switch
        {
            "mysql" => RunAsync(home, server, ["mariadb.exe", "mysql.exe"], ["--binary-mode", "--default-character-set=utf8mb4", database], input, Stream.Null, TransferLimit),
            "postgres" => RunAsync(home, server, ["psql.exe"], ["-X", "-q", "-v", "ON_ERROR_STOP=1", "-d", database, "-f", "-"], input, Stream.Null, TransferLimit),
            _ => throw Unsupported(server),
        });
    }

    /** <summary>A freshly initialised MySQL server has an administrator without a password, while the service may define one.</summary> */
    public static async Task RestorePasswordAsync(Home home, Endpoint server)
    {
        if (server is { Scheme: "mysql", Password: not "" })
        {
            var password = server.Password.Replace(@"\", @"\\").Replace("'", @"\'");
            using var input = new MemoryStream(Encoding.UTF8.GetBytes($"ALTER USER 'root'@'localhost' IDENTIFIED BY '{password}';\n"));
            await LoadAsync(home, server with { Password = "" }, "mysql", input);
        }
    }

    private static VhostelException Unsupported(Endpoint server) => new($"Usługa {server.Name} nie pozwala zarządzać bazami z tego miejsca.");

    private static async Task<string> QueryAsync(Home home, Endpoint server, string sql, string database = AdministrativeDatabase)
    {
        using var output = new MemoryStream();
        await (server.Scheme switch
        {
            "mysql" => RunAsync(home, server, ["mariadb.exe", "mysql.exe"], ["--batch", "--skip-column-names", "-e", sql], null, output, QueryLimit),
            "postgres" => RunAsync(home, server, ["psql.exe"], ["-X", "-d", database, "-q", "-A", "-t", "-F", "\t", "-v", "ON_ERROR_STOP=1", "-c", sql], null, output, QueryLimit),
            _ => throw Unsupported(server),
        });
        return Encoding.UTF8.GetString(output.ToArray());
    }

    /** <summary>Runs a program shipped with the server, with the administrative account of that server.</summary> */
    private static async Task RunAsync(Home home, Endpoint server, string[] files, string[] arguments, Stream? input, Stream output, TimeSpan timeout)
    {
        var directory = Path.Combine(new RuntimeStore(home).Resolve(server.Component, server.Version).Directory, "bin");
        var client = files.Select(file => Path.Combine(directory, file)).FirstOrDefault(File.Exists)
            ?? throw new VhostelException($"W katalogu {directory} nie ma pliku {files[^1]}.");
        string[] account = server.Scheme == "mysql"
            ? ["--no-defaults", "-h", server.Address, "-P", server.Port.ToString(), "-u", "root"]
            : ["-w", "-h", server.Address, "-p", server.Port.ToString(), "-U", "postgres"];
        var start = new ProcessStartInfo(client, account.Concat(arguments))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["PGCLIENTENCODING"] = "UTF8";
        if (server.Password != "")
        {
            start.Environment[server.Scheme == "mysql" ? "MYSQL_PWD" : "PGPASSWORD"] = server.Password;
        }

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(timeout);
        try
        {
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            var reading = process.StandardOutput.BaseStream.CopyToAsync(output, limit.Token);
            var sending = SendAsync(process, input, limit.Token);
            await process.WaitForExitAsync(limit.Token);
            var message = (await errors).Trim();
            if (process.ExitCode != 0)
            {
                throw new VhostelException($"Serwer {server.Name} zgłosił błąd: {message}");
            }

            await Task.WhenAll(reading, sending);
        }
        catch (OperationCanceledException)
        {
            throw new VhostelException($"Program {client} nie odpowiedział w ciągu {timeout.TotalSeconds:0} sekund.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    /** <summary>A client that stops at an error closes its input; its exit code and message explain the reason.</summary> */
    private static async Task SendAsync(Process process, Stream? input, CancellationToken limit)
    {
        await using var target = process.StandardInput.BaseStream;
        if (input is null)
        {
            return;
        }

        var buffer = new byte[128 * 1024];
        for (int count; (count = await input.ReadAsync(buffer, limit)) > 0;)
        {
            try
            {
                await target.WriteAsync(buffer.AsMemory(0, count), limit);
            }
            catch (IOException)
            {
                return;
            }
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_-]{0,62}\z")]
    private static partial Regex Name();

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex NotAllowed();
}
