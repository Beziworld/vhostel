using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Vhostel.Core;
using static Vhostel.Core.Language;

namespace Vhostel.Tests;

public static partial class FixedLanguage
{
    /** <summary>Messages are compared with the source texts, whatever the language of Windows is.</summary> */
    [ModuleInitializer]
    public static void Initialise() => Use("pl");
}

public sealed partial class LanguageTests
{
    [Fact]
    public void Every_dictionary_covers_the_same_texts() =>
        Assert.Equal(Load("en").Keys.Order(), Load("de").Keys.Order());

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Translations_keep_placeholders_and_are_complete(string code)
    {
        foreach (var (key, text) in Load(code))
        {
            Assert.Equal(Placeholder().Matches(key).Select(match => match.Value).Order(), Placeholder().Matches(text).Select(match => match.Value).Order());
            Assert.DoesNotMatch("[ąęłńśźżĄĘŁŃŚŹŻ]", text);
        }
    }

    [Theory]
    [InlineData("src/Vhostel.App", "*.cs")]
    [InlineData("src/Vhostel.Cli", "*.cs")]
    [InlineData("src/Vhostel.Core", "*.cs")]
    [InlineData("src/Vhostel.App/ui", "app.js")]
    public void Every_fixed_text_in_the_source_is_translated(string directory, string pattern)
    {
        var known = Load("en").Keys.ToHashSet();
        var literal = pattern == "app.js" ? Script() : Literal();
        var files = Directory.GetFiles(Path.Combine(Repository(), directory), pattern);
        var missing = files.SelectMany(file => literal.Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value))
            .Select(text => text.Replace("\\\"", "\"").Replace("\\n", "\n"))
            .Where(text => Polish().IsMatch(text) && !text.Contains('{') && !text.Contains('<') && !known.Contains(text));
        Assert.Empty(missing);
    }

    [Fact]
    public void Comments_of_settings_files_are_translated_without_touching_values()
    {
        var original = Home.ReadDefault("vhostel.yml");
        try
        {
            Use("de");
            var translated = TranslateComments(original);
            Assert.DoesNotMatch("[ąęłńśźżĄĘŁŃŚŹŻ]", translated);
            Assert.Equal(Values(original), Values(translated));
            Assert.Equal("Port 80 wird von nginx belegt. Port 8080 wird verwendet.", Tr($"Port {80} zajmuje {"nginx"}. Używam portu {8080}."));
        }
        finally
        {
            Use("pl");
        }
    }

    private static IEnumerable<string> Values(string yaml) => yaml.Split('\n').Where(line => !line.StartsWith('#'));

    private static string Repository([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));

    [GeneratedRegex(@"\{\d\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"(?<![$\\])""((?:[^""\\\r\n]|\\.)*)""")]
    private static partial Regex Literal();

    [GeneratedRegex(@"'((?:[^'\\\r\n]|\\.)*)'")]
    private static partial Regex Script();

    [GeneratedRegex("[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]")]
    private static partial Regex Polish();
}
