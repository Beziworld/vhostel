using System.Text;

namespace Vhostel.Core;

/** <summary>Maintains a delimited block in the system hosts file and leaves all other lines untouched.</summary> */
public static class HostsFile
{
    private const string Begin = "# BEGIN Vhostel";
    private const string End = "# END Vhostel";

    public static string SystemPath { get; } = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");

    public static string Render(string current, string address, IReadOnlyCollection<string> names)
    {
        var lines = current.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').ToList();
        var begin = lines.FindIndex(line => line.Trim() == Begin);
        if (begin >= 0)
        {
            var end = lines.FindIndex(begin, line => line.Trim() == End);
            if (end < 0)
            {
                throw new VhostelException($"Plik hosts ma uszkodzony blok Vhostela: brak wiersza \"{End}\".");
            }

            lines.RemoveRange(begin, end - begin + 1);
        }

        if (names.Count > 0)
        {
            lines.Add(Begin);
            lines.AddRange(names.Order(StringComparer.Ordinal).Select(name => $"{address} {Validation.Domain(name)}"));
            lines.Add(End);
        }

        return string.Join("\r\n", lines) + "\r\n";
    }

    /** <summary>Names listed in the managed block.</summary> */
    public static List<string> Managed(string current) =>
        [.. current.ReplaceLineEndings("\n").Split('\n').SkipWhile(line => line.Trim() != Begin).Skip(1).TakeWhile(line => line.Trim() != End)
            .SelectMany(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1))];

    public static List<string> Missing(string current, string address, IEnumerable<string> names)
    {
        var present = current.Split('\n').Select(line => line.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length > 1 && parts[0] == address).SelectMany(parts => parts.Skip(1))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. names.Where(name => !present.Contains(name))];
    }

    // Latin-1 maps every byte to one character, which preserves content in any legacy encoding.
    public static string Read() => File.Exists(SystemPath) ? File.ReadAllText(SystemPath, Encoding.Latin1) : "";

    /** <summary>Writes the file after storing a copy; requires administrator rights.</summary> */
    public static void Write(string content, string backup)
    {
        if (File.Exists(SystemPath))
        {
            File.Copy(SystemPath, backup, true);
        }

        File.WriteAllText(SystemPath, content, Encoding.Latin1);
    }
}
