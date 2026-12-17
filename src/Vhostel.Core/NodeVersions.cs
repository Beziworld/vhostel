using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/**
 * <summary>
 * Version of Node.js or Python used by a site. Source is site, project, default or system; Runtime is null for the one from Windows.
 * Missing is the version requested by the project that is not installed, and File is where the project requests it.
 * </summary>
 */
public sealed record ToolChoice(string Source, string Specification, Runtime? Runtime, string File = "", string Missing = "");

/** <summary>Newest release of a Node.js or Python line.</summary> */
public sealed record NodeLine(string Line, string Version, bool Lts);

/** <summary>Selects a Node.js version for every project separately, without changing the whole system.</summary> */
public static class NodeVersions
{
    public const string Id = "node";

    /** <summary>Value of a site that always uses Node.js installed in Windows.</summary> */
    public const string System = "system";

    private const string Index = "https://nodejs.org/dist/index.json";
    private const int OldestLine = 10;

    /** <summary>Code names of long-term support lines, which are allowed in .nvmrc.</summary> */
    private static readonly Dictionary<string, string> CodeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dubnium"] = "10", ["erbium"] = "12", ["fermium"] = "14", ["gallium"] = "16", ["hydrogen"] = "18", ["iron"] = "20", ["jod"] = "22", ["krypton"] = "24", ["lithium"] = "26",
    };

    /** <summary>The order is: the site, files of the project, the default version and finally Windows.</summary> */
    public static ToolChoice Choose(Settings settings, RuntimeStore store, SiteConfig site) => Choose(Id, site.Node, settings.Node, Requested(site.Path), store);

    /** <summary>Common rules for every tool chosen per site.</summary> */
    internal static ToolChoice Choose(string id, string own, string standard, (string File, string Version) requested, RuntimeStore store)
    {
        if (own == System)
        {
            return new ToolChoice(System, "", null);
        }

        if (own != "")
        {
            return new ToolChoice("site", own, store.Resolve(id, own));
        }

        var (file, wanted) = requested;
        var installed = store.List(id);
        Runtime? Find(string specification) => specification == "" ? null : installed.FirstOrDefault(runtime => RuntimeStore.Matches(runtime.Version, specification));
        if (Find(wanted) is { } found)
        {
            return new ToolChoice("project", wanted, found, file);
        }

        return Find(standard) is { } usual
            ? new ToolChoice("default", standard, usual, file, wanted)
            : new ToolChoice(System, "", null, file, wanted);
    }

    /** <summary>Reads the version from .nvmrc, .node-version or package.json; both texts are empty when none is stated clearly.</summary> */
    public static (string File, string Version) Requested(string directory)
    {
        foreach (var name in new[] { ".nvmrc", ".node-version" })
        {
            if (Read(Path.Combine(directory, name)) is { } text
                && text.Split('\n').Select(line => line.Split('#')[0].Trim()).FirstOrDefault(line => line != "") is { } first && Normalize(first) is { Length: > 0 } version)
            {
                return (name, version);
            }
        }

        return Read(Path.Combine(directory, "package.json")) is { } json && Engine(json) is { Length: > 0 } engine ? ("package.json", engine) : ("", "");
    }

    /** <summary>Converts v20.11.1, 20, lts/iron, ^20.1 or 20.x to a line or an exact number; open ranges give an empty text.</summary> */
    public static string Normalize(string text)
    {
        text = text.Trim();
        if (text.StartsWith("lts/", StringComparison.OrdinalIgnoreCase))
        {
            return CodeNames.GetValueOrDefault(text["lts/".Length..], "");
        }

        var match = Regex.Match(text, @"\A(?<range>[\^~]?)\s*v?(?<major>\d{1,3})(?:\.(?<minor>\d+|[xX*]))?(?:\.(?<patch>\d+|[xX*]))?\z");
        if (!match.Success)
        {
            return "";
        }

        var kept = match.Groups["range"].Value switch { "^" => 1, "~" => 2, _ => 3 };
        return string.Join('.', new[] { "major", "minor", "patch" }.Take(kept).Select(name => match.Groups[name].Value).TakeWhile(part => part != "" && char.IsAsciiDigit(part[0])));
    }

    public static async Task<List<NodeLine>> AvailableAsync() => ParseLines(await RuntimeStore.GetTextAsync(new Uri(Index)));

    /** <summary>Newest stable release of every line with an archive for Windows, newest line first.</summary> */
    public static List<NodeLine> ParseLines(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray()
            .Where(item => item.GetProperty("files").EnumerateArray().Any(file => file.GetString() == "win-x64-zip"))
            .Select(item => (Version: item.GetProperty("version").GetString()!.TrimStart('v'), Lts: item.GetProperty("lts").ValueKind == JsonValueKind.String))
            .Where(item => Regex.IsMatch(item.Version, @"\A\d+\.\d+\.\d+\z") && RuntimeStore.ParseVersion(item.Version).Major >= OldestLine)
            .GroupBy(item => RuntimeStore.ParseVersion(item.Version).Major).OrderByDescending(line => line.Key)
            .Select(line => line.MaxBy(item => RuntimeStore.ParseVersion(item.Version)))
            .Select(item => new NodeLine(item.Version.Split('.')[0], item.Version, item.Lts))];
    }

    /** <summary>Global npm packages of a line; they are kept outside of the version directory, so that an update does not remove them.</summary> */
    public static string GlobalDirectory(Home home, Runtime node) => Path.Combine(home.Root, "tools", "npm", node.Version.Split('.')[0]);

    /** <summary>Directories of programs: global packages of the line come after Node.js itself.</summary> */
    public static IEnumerable<string> Directories(Home home, Runtime? node) => node is null ? [] : [node.Directory, GlobalDirectory(home, node)];

    public static Dictionary<string, string> Environment(Home home, Runtime? node) => node is null ? [] : new()
    {
        // npx fails when the directory of global packages does not exist.
        ["npm_config_prefix"] = Directory.CreateDirectory(GlobalDirectory(home, node)).FullName,
        ["npm_config_cache"] = Path.Combine(home.Root, "tools", "npm", "cache"),
    };

    /** <summary>Script started by node.exe directly, because arguments of .cmd files are interpreted by the command line again.</summary> */
    public static string Script(Runtime node, string tool) => Path.Combine(node.Directory, "node_modules", "npm", "bin", tool + "-cli.js");

    private static string Engine(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("engines", out var engines) && engines.ValueKind == JsonValueKind.Object
                && engines.TryGetProperty("node", out var node) && node.ValueKind == JsonValueKind.String ? Normalize(node.GetString()!) : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    internal static string? Read(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
