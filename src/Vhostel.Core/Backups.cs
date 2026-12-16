using System.Globalization;
using System.IO.Compression;

namespace Vhostel.Core;

/** <summary>A stored copy of a database; Automatic copies precede an operation that destroys data.</summary> */
public sealed record Backup(string File, long Bytes, DateTime Created, bool Automatic)
{
    /** <summary>Database under the name used by the server, which names the directory of its copies.</summary> */
    public string Database { get; init; } = "";
}

/**
 * <summary>
 * Exports, imports and copies of databases. Copies are compressed SQL files below backups/{service}/{database},
 * so they can be read without this program.
 * </summary>
 */
public static class Backups
{
    private const string Extension = ".sql.gz";
    private const string AutomaticSuffix = "-auto";

    public static string Folder(Home home, string service, string database)
    {
        Databases.RequireName(database);
        return Path.Combine(home.Root, "backups", Validation.ServiceName(service), database);
    }

    public static List<Backup> List(Home home, string service, string database)
    {
        var folder = new DirectoryInfo(Folder(home, service, database));
        return folder.Exists
            ? [.. folder.GetFiles("*" + Extension).OrderByDescending(file => file.Name, StringComparer.Ordinal)
                .Select(file => new Backup(file.Name, file.Length, file.LastWriteTime, file.Name.EndsWith(AutomaticSuffix + Extension, StringComparison.Ordinal)))]
            : [];
    }

    public static async Task<Backup> CreateAsync(Home home, Endpoint server, string database, bool automatic = false)
    {
        var folder = Directory.CreateDirectory(Folder(home, server.Name, database)).FullName;
        var name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + (automatic ? AutomaticSuffix : "") + Extension;
        var file = new FileInfo(Path.Combine(folder, name));
        await ExportAsync(home, server, database, file.FullName);
        file.Refresh();
        return new Backup(file.Name, file.Length, file.LastWriteTime, automatic) { Database = database };
    }

    /** <summary>Writes a database to a file, compressed when its name ends with .gz. An existing file is replaced only by a complete one.</summary> */
    public static async Task ExportAsync(Home home, Endpoint server, string database, string target)
    {
        var temporary = target + ".tmp";
        try
        {
            await using (var file = File.Create(temporary))
            await using (Stream output = IsCompressed(target) ? new GZipStream(file, CompressionLevel.Optimal) : file)
            {
                await Databases.DumpAsync(home, server, database, output);
            }

            File.Move(temporary, target, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new VhostelException($"Nie można zapisać pliku {target}: {exception.Message}", exception);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /**
     * <summary>Runs an SQL file in a database, which is created when missing. A failed import brings the previous content back.</summary>
     * <returns>The copy of the previous content, or null when there was nothing to save.</returns>
     */
    public static async Task<Backup?> ImportAsync(Home home, Endpoint server, string database, string source)
    {
        await VerifyAsync(source);
        var safety = await ProtectAsync(home, server, database);
        if (safety is null)
        {
            await Databases.CreateAsync(home, server, database);
        }

        await LoadOrReturnAsync(home, server, database, source, safety);
        return safety;
    }

    /** <summary>Replaces a database by a stored copy; the replaced content is copied first and comes back when the copy cannot be loaded.</summary> */
    public static async Task<Backup?> RestoreAsync(Home home, Endpoint server, string database, string file)
    {
        var source = Existing(home, server.Name, database, file);
        await VerifyAsync(source);
        var safety = await ProtectAsync(home, server, database);
        await RecreateAsync(home, server, database, safety is not null);
        await LoadOrReturnAsync(home, server, database, source, safety);
        return safety;
    }

    /** <summary>Deletes a database after copying its content; a numbered Redis database is emptied without a copy.</summary> */
    public static async Task<Backup?> DropAsync(Home home, Endpoint server, string database)
    {
        var safety = server.Scheme == "redis" ? null : await ProtectAsync(home, server, database);
        await Databases.DropAsync(home, server, database);
        return safety;
    }

    public static void Remove(Home home, string service, string database, string file) => File.Delete(Existing(home, service, database, file));

    private static string Existing(Home home, string service, string database, string file)
    {
        var path = Path.Combine(Folder(home, service, database), file);
        return Path.GetFileName(file) == file && file.EndsWith(Extension, StringComparison.Ordinal) && File.Exists(path)
            ? path
            : throw new VhostelException($"Nie ma kopii {file}.");
    }

    private static async Task<Backup?> ProtectAsync(Home home, Endpoint server, string database) =>
        await Databases.FindAsync(home, server, database) is { } current ? await CreateAsync(home, server, current.Name, true) : null;

    private static async Task RecreateAsync(Home home, Endpoint server, string database, bool exists)
    {
        if (exists)
        {
            await Databases.DropAsync(home, server, database);
        }

        await Databases.CreateAsync(home, server, database);
    }

    private static async Task LoadOrReturnAsync(Home home, Endpoint server, string database, string source, Backup? safety)
    {
        try
        {
            await LoadAsync(home, server, database, source);
        }
        catch (Exception exception) when (exception is VhostelException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (safety is null)
            {
                throw new VhostelException($"Import nie powiódł się: {exception.Message}", exception);
            }

            try
            {
                await RecreateAsync(home, server, database, true);
                await LoadAsync(home, server, database, Existing(home, server.Name, safety.Database, safety.File));
            }
            catch (Exception second) when (second is VhostelException or IOException or InvalidDataException)
            {
                throw new VhostelException($"Import nie powiódł się: {exception.Message} Poprzednia zawartość bazy jest w kopii {safety.File}.", exception);
            }

            throw new VhostelException($"Import nie powiódł się: {exception.Message} Przywrócono poprzednią zawartość bazy.", exception);
        }
    }

    /** <summary>Reads the whole file before anything is changed, because a damaged archive reveals itself only at its end.</summary> */
    private static async Task VerifyAsync(string source)
    {
        if (!File.Exists(source))
        {
            throw new VhostelException($"Nie ma pliku {source}.");
        }

        try
        {
            await ReadAsync(source, input => input.CopyToAsync(Stream.Null));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new VhostelException($"Nie można odczytać pliku {source}: {exception.Message}", exception);
        }
    }

    private static Task LoadAsync(Home home, Endpoint server, string database, string source) =>
        ReadAsync(source, input => Databases.LoadAsync(home, server, database, input));

    private static async Task ReadAsync(string source, Func<Stream, Task> read)
    {
        await using var file = File.OpenRead(source);
        using var archive = source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? new ZipArchive(file) : null;
        var entry = archive?.Entries.FirstOrDefault(item => item.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase));
        if (archive is not null && entry is null)
        {
            throw new VhostelException($"W archiwum {source} nie ma pliku .sql.");
        }

        await using var input = entry is not null ? entry.Open() : IsCompressed(source) ? new GZipStream(file, CompressionMode.Decompress) : file;
        await read(input);
    }

    private static bool IsCompressed(string file) => file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
}
