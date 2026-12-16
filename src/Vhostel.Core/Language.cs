using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/**
 * <summary>
 * Translates messages. The Polish text written in the code is the key; every other language has one
 * dictionary in Defaults/lang, shared by the window, the background program and the terminal.
 * </summary>
 */
public static partial class Language
{
    public static readonly string[] Codes = ["pl", "en", "de"];

    private static FrozenDictionary<string, string> _texts = FrozenDictionary<string, string>.Empty;

    static Language() => Use("");

    public static string Current { get; private set; } = "";

    public static IReadOnlyDictionary<string, string> Texts => _texts;

    /** <summary>Selects a language; an empty code follows the display language of Windows.</summary> */
    public static void Use(string code)
    {
        code = Codes.Contains(code) ? code : System();
        if (code == Current)
        {
            return;
        }

        _texts = code == "pl" ? FrozenDictionary<string, string>.Empty : Load(code).ToFrozenDictionary();
        Current = code;
    }

    /** <summary>Applies the language stored in the settings file, even when the file has errors elsewhere.</summary> */
    public static void UseSettings(Home home) =>
        Use(File.Exists(home.SettingsFile) && Setting().Match(File.ReadAllText(home.SettingsFile)) is { Success: true } match ? match.Groups[1].Value : "");

    public static Dictionary<string, string> Load(string code) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(Home.ReadDefault($"lang/{code}.json"))!;

    public static string Tr(string text) => _texts.GetValueOrDefault(text, text);

    public static string Tr(Message message) => message.ToString();

    /** <summary>Translates comments of a bundled settings file and leaves the settings themselves unchanged.</summary> */
    public static string TranslateComments(string yaml) => Comment().Replace(yaml, match => match.Groups[1].Value + Tr(match.Groups[2].Value));

    private static string System() => (GetUserDefaultUILanguage() & 0x3FF) switch
    {
        0x15 => "pl",
        0x07 => "de",
        _ => "en",
    };

    [GeneratedRegex("^language:[ \"']*([a-z]*)", RegexOptions.Multiline)]
    private static partial Regex Setting();

    [GeneratedRegex(@"(?<=^|\s)(#\s+)([^#\r\n]+?)(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex Comment();

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}

/** <summary>Interpolated text that keeps its template, so that the template can be translated before values are inserted.</summary> */
[InterpolatedStringHandler]
public sealed class Message(int literalLength, int formattedCount)
{
    private readonly StringBuilder _template = new(literalLength + formattedCount * 3);
    private readonly List<string> _values = new(formattedCount);

    public void AppendLiteral(string text) => _template.Append(text.Replace("{", "{{").Replace("}", "}}"));

    public void AppendFormatted<T>(T value, int alignment = 0, string? format = null)
    {
        _template.Append('{').Append(_values.Count).Append('}');
        _values.Add(string.Format(CultureInfo.InvariantCulture, $"{{0,{alignment}{(format is null ? "" : ":" + format)}}}", value));
    }

    public override string ToString() => string.Format(CultureInfo.InvariantCulture, Language.Tr(_template.ToString()), [.. _values]);
}
