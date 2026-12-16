using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>Database that an application is configured to use at the moment.</summary> */
public sealed record AppDatabase(string File, string Host, int Port, string Name);

/** <summary>Reads connection details from configuration files of popular applications, without changing them.</summary> */
public static class AppSettings
{
    private const int DefaultPort = 3306;

    public static AppDatabase? Database(string directory)
    {
        if (Read(directory, ".env") is { } env && Variable(env, "DB_DATABASE") is { Length: > 0 } name)
        {
            return Create(".env", Variable(env, "DB_HOST") ?? "127.0.0.1", Variable(env, "DB_PORT") ?? "", name);
        }

        if (Read(directory, "wp-config.php") is { } wordpress && Constant(wordpress, "DB_NAME") is { } wordpressName)
        {
            return Create("wp-config.php", Constant(wordpress, "DB_HOST") ?? "localhost", "", wordpressName);
        }

        if (Read(directory, "configuration.php") is { } joomla && Property(joomla, "db") is { } joomlaName)
        {
            return Create("configuration.php", Property(joomla, "host") ?? "localhost", "", joomlaName);
        }

        return null;
    }

    private static AppDatabase Create(string file, string host, string port, string name)
    {
        var parts = host.Split(':', 2);
        return new AppDatabase(file, parts[0], int.TryParse(parts.Length == 2 ? parts[1] : port, out var number) ? number : DefaultPort, name);
    }

    private static string? Read(string directory, string name)
    {
        var file = Path.Combine(directory, name);
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Variable(string text, string key) => Value(text, $@"^[ \t]*{key}[ \t]*=[ \t]*[""']?([^""'\r\n#]*)");

    private static string? Constant(string text, string key) => Value(text, $@"^[ \t]*define\(\s*['""]{key}['""]\s*,\s*['""]([^'""]*)['""]");

    private static string? Property(string text, string key) => Value(text, $@"^[ \t]*(?:public|var)\s+\${key}\s*=\s*['""]([^'""]*)['""]");

    private static string? Value(string text, string pattern) =>
        Regex.Match(text, pattern, RegexOptions.Multiline) is { Success: true } match ? match.Groups[1].Value.Trim() : null;
}
