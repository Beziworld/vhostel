namespace Vhostel.Core;

/** <summary>Downloads the PHP debugger from its project and keeps it outside of the PHP directories.</summary> */
public static class Xdebug
{
    private static readonly RecipeSource Source = new()
    {
        Url = "https://xdebug.org/download/historical",
        Pattern = @"title=""SHA256:(?:&nbsp;|\s)*(?<sha256>[0-9a-f]{64})""\s+href='/files/(?<file>php_xdebug-(?<version>\d+\.\d+\.\d+)-(?<php>\d+\.\d+)-(?:nts-)?v[cs]\d+-(?:nts-)?x86_64\.dll)'",
        Download = "https://xdebug.org/files/{file}",
    };

    private static string Folder(Home home, Runtime php) => Path.Combine(home.Root, "tools", "xdebug", RuntimeStore.Line(php.Version));

    /** <summary>Returns the library matching the PHP line, or null when it has not been downloaded.</summary> */
    public static string? Find(Home home, Runtime php)
    {
        var own = Path.Combine(php.Directory, "ext", "php_xdebug.dll");
        var folder = Folder(home, php);
        return File.Exists(own) ? own : Directory.Exists(folder) ? Directory.GetFiles(folder, "*.dll").OrderByDescending(Version).FirstOrDefault() : null;
    }

    public static async Task EnsureAsync(Home home, Runtime php, Action<string> log)
    {
        if (Find(home, php) is not null)
        {
            return;
        }

        var offer = Select(await RuntimeStore.GetTextAsync(new Uri(Source.Url)), RuntimeStore.Line(php.Version))
            ?? throw new VhostelException($"Autorzy Xdebug nie wydali jeszcze wersji dla PHP {RuntimeStore.Line(php.Version)}.");
        var target = Path.Combine(Directory.CreateDirectory(Folder(home, php)).FullName, Path.GetFileName(offer.Url.AbsolutePath));
        var temporary = target + ".tmp";
        try
        {
            await RuntimeStore.DownloadAsync(offer, temporary, log, null);
            File.Move(temporary, target, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /** <summary>Newest stable build without thread safety for a PHP line. Older builds name the variant after the compiler.</summary> */
    public static Offer? Select(string html, string line) => RuntimeStore.ParseHtmlIndex(html, Source)
        .Where(offer => offer.Url.AbsolutePath.Contains("-nts-", StringComparison.Ordinal) && offer.Url.AbsolutePath.Contains($"-{offer.Version}-{line}-", StringComparison.Ordinal))
        .MaxBy(offer => RuntimeStore.ParseVersion(offer.Version));

    private static Version Version(string file) => RuntimeStore.ParseVersion(Path.GetFileName(file).Split('-')[1]);
}
