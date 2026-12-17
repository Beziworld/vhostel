using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>A version offered by a download source; Sha256 is null when the vendor publishes none.</summary> */
public sealed record Offer(string Version, Uri Url, string? Sha256, Uri? Checksum = null);

/** <summary>Installs, links and resolves component versions kept side by side.</summary> */
public sealed class RuntimeStore(Home home)
{
    private const string ManifestName = "vhostel-runtime.yml";

    /** <summary>STATUS_DLL_NOT_FOUND, returned by the Windows loader.</summary> */
    private const int DllNotFound = unchecked((int)0xC0000135);

    private static readonly HttpClient Http = CreateClient();

    public List<Runtime> List(string? id = null)
    {
        var result = new List<Runtime>();
        foreach (var store in Directory.GetDirectories(home.Runtimes).SelectMany(Directory.GetDirectories))
        {
            var file = Path.Combine(store, ManifestName);
            if (!File.Exists(file))
            {
                continue;
            }

            var manifest = Home.Parse<RuntimeManifest>(File.ReadAllText(file), file);
            if (id is null || manifest.Id == id)
            {
                result.Add(new Runtime(manifest.Id, manifest.Version, manifest.Path == "" ? store : manifest.Path, manifest.Origin, store));
            }
        }

        return [.. result.OrderBy(r => r.Id, StringComparer.Ordinal).ThenByDescending(r => ParseVersion(r.Version)).ThenBy(r => r.IsLinked)];
    }

    /** <summary>Finds the newest version matching an exact number, a release line, or an empty specification.</summary> */
    public Runtime Resolve(string id, string specification)
    {
        var installed = List(id);
        var match = installed.FirstOrDefault(r => Matches(r.Version, specification));
        if (match is null)
        {
            var wanted = specification == "" ? id : $"{id} {specification}";
            var present = installed.Count == 0 ? Tr("brak") : string.Join(", ", installed.Select(r => r.Version));
            throw new VhostelException($"Brak wersji {wanted} (zainstalowane: {present}). Użyj: vhostel install {wanted}");
        }

        return match;
    }

    public static bool Matches(string version, string specification) =>
        specification == "" || version == specification || version.StartsWith(specification + ".", StringComparison.Ordinal);

    public static Version ParseVersion(string text) => Version.TryParse(text, out var version) ? version : new Version(0, 0);

    public async Task<List<Offer>> AvailableAsync(Recipe recipe)
    {
        if (recipe.Sources.Count == 0)
        {
            throw new VhostelException($"Przepis {recipe.Id} nie ma źródła do pobierania.");
        }

        var offers = new List<Offer>();
        foreach (var source in recipe.Sources)
        {
            var index = RequireHttps(source.Url);
            var text = await GetTextAsync(index);
            offers.AddRange(source.Type switch
            {
                "php-releases" => ParsePhpReleases(text, index, source.Variant),
                "html-index" => ParseHtmlIndex(text, source),
                "github-releases" => ParseGitHubReleases(text, source.Pattern),
                "nuget" => ParseNuGetVersions(text, source.Download),
                "python" => await PythonAsync(text, index),
                "mariadb" => await MariaDbAsync(text, index),
                "mysql" => await KeepPublishedAsync(MySqlCandidates(text, recipe)),
                "postgresql" => await KeepPublishedAsync(PostgreSqlCandidates(text)),
                "mongodb" => ParseMongoDb(text),
                _ => throw new VhostelException($"Nieznany typ źródła: {source.Type}"),
            });
        }

        return Merge(recipe, offers);
    }

    /** <summary>Keeps supported versions only and prefers the offer from the earliest source.</summary> */
    public static List<Offer> Merge(Recipe recipe, IEnumerable<Offer> offers) =>
        [.. offers.Where(offer => IsSupported(recipe, offer.Version)).DistinctBy(offer => offer.Version)
            .OrderByDescending(offer => ParseVersion(offer.Version))];

    public static bool IsSupported(Recipe recipe, string version) =>
        recipe.Supported.Count == 0 || recipe.Supported.Any(line => Matches(version, line));

    /** <summary>Reads the machine-readable release list published by the PHP project.</summary> */
    public static List<Offer> ParsePhpReleases(string json, Uri index, string variant)
    {
        var thread = variant.Split('-')[0];
        var architecture = variant.Split('-')[^1];
        var offers = new List<Offer>();
        using var document = JsonDocument.Parse(json);
        foreach (var branch in document.RootElement.EnumerateObject())
        {
            // Build names carry the compiler version in the middle, e.g. nts-vs17-x64.
            foreach (var build in branch.Value.EnumerateObject().Where(b =>
                         b.Name.StartsWith(thread + "-", StringComparison.Ordinal) && b.Name.EndsWith("-" + architecture, StringComparison.Ordinal)))
            {
                if (build.Value.TryGetProperty("zip", out var zip))
                {
                    offers.Add(new Offer(
                        branch.Value.GetProperty("version").GetString()!,
                        new Uri(index, zip.GetProperty("path").GetString()!),
                        zip.GetProperty("sha256").GetString()));
                }
            }
        }

        return offers;
    }

    public static List<Offer> ParseHtmlIndex(string html, RecipeSource source) =>
        [.. Regex.Matches(html, source.Pattern).DistinctBy(match => match.Value).Select(match => new Offer(
            VersionOf(match),
            RequireHttps(Expand(source.Download, match)),
            match.Groups["sha256"] is { Success: true } digest ? digest.Value : null,
            source.Checksum == "" ? null : RequireHttps(Expand(source.Checksum, match))))];

    /** <summary>The named group "version", or the first group of patterns without names.</summary> */
    private static string VersionOf(Match match) => match.Groups["version"] is { Success: true } named ? named.Value : match.Groups[1].Value;

    /** <summary>Fills an address with {match}, {version}, {line} meaning its first two numbers, and any group by name or number.</summary> */
    private static string Expand(string template, Match match) => match.Groups.Values.Aggregate(
        template.Replace("{match}", match.Value).Replace("{version}", VersionOf(match)).Replace("{line}", Line(VersionOf(match))),
        (text, group) => text.Replace($"{{{group.Name}}}", group.Value));

    public static string Line(string version) => string.Join('.', version.Split('.').Take(2));

    /** <summary>Reads stable GitHub releases together with the digests computed by GitHub.</summary> */
    public static List<Offer> ParseGitHubReleases(string json, string pattern)
    {
        using var document = JsonDocument.Parse(json);
        var offers = new List<Offer>();
        foreach (var release in document.RootElement.EnumerateArray().Where(item => !item.GetProperty("prerelease").GetBoolean()))
        {
            foreach (var asset in release.GetProperty("assets").EnumerateArray().Where(item => Regex.IsMatch(item.GetProperty("name").GetString()!, pattern)))
            {
                var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
                offers.Add(new Offer(
                    release.GetProperty("tag_name").GetString()!.TrimStart('v'),
                    RequireHttps(asset.GetProperty("browser_download_url").GetString()!),
                    digest?.StartsWith("sha256:", StringComparison.Ordinal) == true ? digest["sha256:".Length..] : null));
            }
        }

        return offers;
    }

    public static List<Offer> ParseNuGetVersions(string json, string download)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.GetProperty("versions").EnumerateArray().Select(item => item.GetString()!)
            .Where(version => Version.TryParse(version, out _))
            .Select(version => new Offer(version, RequireHttps(download.Replace("{version}", version)), null))];
    }

    /** <summary>Follows the list of current releases to the lists of older ones.</summary> */
    private static async Task<List<Offer>> PythonAsync(string json, Uri index)
    {
        const int limit = 5;
        var offers = new List<Offer>();
        for (var page = 1; ; page++)
        {
            var (found, next) = ParsePython(json, index);
            offers.AddRange(found);
            if (next is null || page == limit)
            {
                return offers;
            }

            (json, index) = (await GetTextAsync(next), next);
        }
    }

    /** <summary>Reads stable 64-bit releases with the standard library and the address of the next list.</summary> */
    public static (List<Offer> Offers, Uri? Next) ParsePython(string json, Uri index)
    {
        using var document = JsonDocument.Parse(json);
        List<Offer> offers = [.. document.RootElement.GetProperty("versions").EnumerateArray()
            .Where(item => Regex.IsMatch(item.GetProperty("id").GetString()!, @"\Apythoncore-3\.\d+-64\z") && Regex.IsMatch(item.GetProperty("sort-version").GetString()!, @"\A\d+\.\d+\.\d+\z"))
            .Select(item => new Offer(
                item.GetProperty("sort-version").GetString()!,
                RequireHttps(new Uri(index, item.GetProperty("url").GetString()!).ToString()),
                item.TryGetProperty("hash", out var hash) && hash.TryGetProperty("sha256", out var digest) ? digest.GetString() : null))];
        return (offers, document.RootElement.TryGetProperty("next", out var next) && next.GetString() is { Length: > 0 } address ? RequireHttps(new Uri(index, address).ToString()) : null);
    }

    /** <summary>Combines the list of stable release lines with the files of each line.</summary> */
    private static async Task<List<Offer>> MariaDbAsync(string json, Uri index)
    {
        using var document = JsonDocument.Parse(json);
        var lines = document.RootElement.GetProperty("major_releases").EnumerateArray()
            .Where(line => line.GetProperty("release_status").GetString() == "Stable")
            .Select(line => line.GetProperty("release_id").GetString()!).ToArray();
        var pages = await Task.WhenAll(lines.Select(line => GetTextAsync(new Uri(index, line + "/"))));
        return [.. pages.SelectMany(ParseMariaDbLine)];
    }

    public static List<Offer> ParseMariaDbLine(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.GetProperty("releases").EnumerateObject().SelectMany(release => release.Value.GetProperty("files").EnumerateArray()
            .Where(file => file.GetProperty("file_name").GetString() == $"mariadb-{release.Name}-winx64.zip")
            .Select(file => new Offer(
                release.Name,
                // The service lists plain HTTP addresses although it supports HTTPS.
                RequireHttps(Regex.Replace(file.GetProperty("file_download_url").GetString()!, "^http:", "https:")),
                file.GetProperty("checksum").GetProperty("sha256sum").GetString())))];
    }

    /** <summary>Derives addresses from release tags; newer files move from one directory to the other over time.</summary> */
    public static List<Offer> MySqlCandidates(string json, Recipe recipe)
    {
        const int releasesPerLine = 3;
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray()
            .Select(item => Regex.Match(item.GetProperty("ref").GetString()!, @"\Arefs/tags/mysql-(\d+\.\d+\.\d+)\z"))
            .Where(match => match.Success).Select(match => match.Groups[1].Value)
            .Where(version => IsSupported(recipe, version))
            .GroupBy(recipe.Line).SelectMany(line => line.OrderByDescending(ParseVersion).Take(releasesPerLine))
            .SelectMany(version => new[] { "archives/mysql", "Downloads/MySQL" }.Select(directory =>
                new Offer(version, new Uri($"https://cdn.mysql.com/{directory}-{recipe.Line(version)}/mysql-{version}-winx64.zip"), null)))];
    }

    /** <summary>Combines supported releases with the packaging revisions used by the official Windows packager.</summary> */
    public static List<Offer> PostgreSqlCandidates(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray().Where(item => item.GetProperty("supported").GetBoolean())
            .Select(item => $"{item.GetProperty("major")}.{item.GetProperty("latestMinor")}")
            .SelectMany(version => new[] { 3, 2, 1 }.Select(revision =>
                new Offer(version, new Uri($"https://get.enterprisedb.com/postgresql/postgresql-{version}-{revision}-windows-x64-binaries.zip"), null)))];
    }

    public static List<Offer> ParseMongoDb(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.GetProperty("versions").EnumerateArray().Where(version => version.GetProperty("production_release").GetBoolean())
            .SelectMany(version => version.GetProperty("downloads").EnumerateArray()
                .Where(item => item.TryGetProperty("target", out var target) && target.GetString() == "windows"
                    && item.TryGetProperty("edition", out var edition) && edition.GetString() == "base")
                .Select(item => item.GetProperty("archive"))
                .Select(archive => new Offer(version.GetProperty("version").GetString()!, RequireHttps(archive.GetProperty("url").GetString()!), archive.GetProperty("sha256").GetString())))];
    }

    private static async Task<List<Offer>> KeepPublishedAsync(List<Offer> candidates)
    {
        var published = await Task.WhenAll(candidates.Select(async offer =>
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, offer.Url);
                using var response = await Http.SendAsync(request);
                return response.IsSuccessStatusCode;
            }
            catch (HttpRequestException)
            {
                return false;
            }
        }));
        return [.. candidates.Where((_, index) => published[index])];
    }

    /** <summary>Finds the SHA-256 checksum in a file that may list other algorithms and other files as well.</summary> */
    public static string ParseChecksum(string text, Uri source, string file = "") =>
        Regex.Match(text.Split('\n').FirstOrDefault(line => file != "" && line.TrimEnd().EndsWith(" " + file, StringComparison.Ordinal)) ?? text, @"\b[0-9A-Fa-f]{64}\b") is { Success: true } match
            ? match.Value
            : throw new VhostelException($"Plik {source} nie zawiera sumy SHA-256.");

    public static async Task<string> GetTextAsync(Uri url)
    {
        try
        {
            return await Http.GetStringAsync(url);
        }
        catch (HttpRequestException exception)
        {
            throw new VhostelException($"Nie udało się pobrać {url}: {exception.Message}", exception);
        }
    }

    public async Task<Runtime> InstallAsync(Recipe recipe, string specification, Action<string> log, Action<int>? progress = null)
    {
        var offer = (await AvailableAsync(recipe)).FirstOrDefault(o => Matches(o.Version, specification))
            ?? throw new VhostelException($"Źródło nie oferuje wersji {recipe.Id} {specification}. Plik ZIP lub katalog dodasz przez: vhostel import {recipe.Id} <ścieżka>");
        if (Directory.Exists(Path.Combine(home.Runtimes, recipe.Id, offer.Version)))
        {
            log(Tr($"{recipe.Id} {offer.Version} jest już zainstalowane."));
            return Resolve(recipe.Id, offer.Version);
        }

        RequirePackages(recipe, offer.Version);
        var archive = Path.Combine(home.Run, $"download-{Guid.NewGuid():N}.zip");
        try
        {
            var hash = await DownloadAsync(offer, archive, log, progress);

            // Some tools are published as a single file instead of an archive.
            return offer.Url.AbsolutePath.EndsWith(".php", StringComparison.Ordinal)
                ? StoreFile(recipe, archive, offer, hash)
                : Unpack(recipe, archive, offer.Url.ToString(), hash);
        }
        finally
        {
            File.Delete(archive);
        }
    }

    /** <summary>Downloads the archive of a version without installing it as a component.</summary> */
    public async Task DownloadAsync(Recipe recipe, string specification, string target, Action<string> log, Action<int>? progress)
    {
        var offer = (await AvailableAsync(recipe)).FirstOrDefault(item => Matches(item.Version, specification))
            ?? throw new VhostelException($"Wydawca nie oferuje teraz {recipe.Name} {specification}.");
        await DownloadAsync(offer, target, log, progress);
    }

    /** <summary>Downloads a file, accepts it only with a matching checksum and returns that checksum.</summary> */
    public static async Task<string> DownloadAsync(Offer offer, string target, Action<string> log, Action<int>? progress)
    {
        var expected = offer.Checksum is null ? offer.Sha256 : ParseChecksum(await GetTextAsync(offer.Checksum), offer.Checksum, Path.GetFileName(offer.Url.AbsolutePath));
        log(Tr($"Pobieranie {offer.Url}"));
        var hash = await DownloadAsync(offer.Url, target, progress);
        if (expected is null)
        {
            log(Tr("Uwaga: źródło nie podaje sumy SHA-256, autentyczność opiera się na HTTPS."));
        }
        else if (!string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new VhostelException($"Suma SHA-256 pliku {offer.Url} jest nieprawidłowa. Plik odrzucono.");
        }

        return hash;
    }

    /** <summary>Links an existing directory without copying it, or unpacks a local archive.</summary> */
    public Runtime Import(Recipe recipe, string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (File.Exists(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            string hash;
            using (var stream = File.OpenRead(path))
            {
                hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            }

            return Unpack(recipe, path, path, hash);
        }

        if (!Directory.Exists(path))
        {
            throw new VhostelException($"Nie znaleziono katalogu ani pliku ZIP: {path}");
        }

        var version = Detect(recipe, path);
        RequireSupported(recipe, version);
        var store = Path.Combine(home.Runtimes, recipe.Id, $"{version}-{Home.Hash(path.ToUpperInvariant())[..6]}");
        Directory.CreateDirectory(store);
        WriteManifest(store, new RuntimeManifest { Id = recipe.Id, Version = version, Path = path, Origin = "local" });
        return new Runtime(recipe.Id, version, path, "local", store);
    }

    /** <summary>Removes a version; for linked runtimes only the link is removed.</summary> */
    public static void Remove(Runtime runtime)
    {
        try
        {
            Directory.Delete(runtime.StoreDirectory, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new VhostelException($"Nie można usunąć {runtime.StoreDirectory}. Zatrzymaj Vhostela i spróbuj ponownie.", exception);
        }
    }

    /** <summary>Downloads the public certificate authorities published by the curl project.</summary> */
    public Task EnsureCertificateBundleAsync() =>
        EnsureFileAsync("https://curl.se/ca/cacert.pem", "https://curl.se/ca/cacert.pem.sha256", Path.Combine(home.Certs, "cacert.pem"));

    /** <summary>Downloads a file once and accepts it only when it matches the checksum published next to it.</summary> */
    public static async Task EnsureFileAsync(string url, string checksumUrl, string target)
    {
        if (File.Exists(target))
        {
            return;
        }

        var temporary = target + ".tmp";
        try
        {
            var expected = ParseChecksum(await GetTextAsync(RequireHttps(checksumUrl)), RequireHttps(checksumUrl));
            var actual = await DownloadAsync(RequireHttps(url), temporary);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new VhostelException($"Suma SHA-256 pliku {url} jest nieprawidłowa. Plik odrzucono.");
            }

            File.Move(temporary, target, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /** <summary>Runs a program to completion and returns its combined output.</summary> */
    public static (int ExitCode, string Output) Execute(string file, IEnumerable<string> arguments, string directory) =>
        Execute(new ProcessStartInfo(file, arguments), directory);

    /** <summary>Variant accepting a verbatim command line.</summary> */
    public static (int ExitCode, string Output) Execute(string file, string arguments, string directory, int timeoutSeconds = 30) =>
        Execute(new ProcessStartInfo(file, arguments), directory, timeoutSeconds);

    private static (int ExitCode, string Output) Execute(ProcessStartInfo start, string directory, int timeoutSeconds = 30)
    {
        var file = start.FileName;
        start.WorkingDirectory = directory;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.CreateNoWindow = true;
        using var process = Process.Start(start)!;
        var output = Task.Factory.StartNew(process.StandardOutput.ReadToEnd, TaskCreationOptions.LongRunning);
        var error = Task.Factory.StartNew(process.StandardError.ReadToEnd, TaskCreationOptions.LongRunning);
        if (!process.WaitForExit(timeoutSeconds * 1000))
        {
            process.Kill(true);
            throw new VhostelException($"Program {file} nie odpowiedział w ciągu {timeoutSeconds} sekund.");
        }

        return (process.ExitCode, (output.Result + error.Result).Trim());
    }

    private Runtime StoreFile(Recipe recipe, string file, Offer offer, string hash)
    {
        var target = Directory.CreateDirectory(Path.Combine(home.Runtimes, recipe.Id, offer.Version)).FullName;
        File.Move(file, Path.Combine(target, recipe.Detect.File), true);
        WriteManifest(target, new RuntimeManifest { Id = recipe.Id, Version = offer.Version, Origin = offer.Url.ToString(), Sha256 = hash });
        return new Runtime(recipe.Id, offer.Version, target, offer.Url.ToString(), target);
    }

    private Runtime Unpack(Recipe recipe, string archive, string origin, string hash)
    {
        var parent = Directory.CreateDirectory(Path.Combine(home.Runtimes, recipe.Id)).FullName;
        var staging = Path.Combine(home.Run, $"unpack-{Guid.NewGuid():N}");
        try
        {
            ZipFile.ExtractToDirectory(archive, staging);
            var content = staging;
            if (!File.Exists(Path.Combine(content, recipe.Detect.File))
                && Directory.GetFileSystemEntries(content) is [var single] && Directory.Exists(single))
            {
                content = single;
            }

            // NuGet packages keep programs in this directory.
            if (!File.Exists(Path.Combine(content, recipe.Detect.File)) && File.Exists(Path.Combine(content, "tools", recipe.Detect.File)))
            {
                content = Path.Combine(content, "tools");
            }

            var version = Detect(recipe, content);
            RequireSupported(recipe, version);
            var target = Path.Combine(parent, version);
            if (Directory.Exists(target))
            {
                throw new VhostelException($"{recipe.Id} {version} jest już zainstalowane.");
            }

            WriteManifest(content, new RuntimeManifest { Id = recipe.Id, Version = version, Origin = origin, Sha256 = hash });
            MoveWithRetry(content, target);
            return new Runtime(recipe.Id, version, target, origin, target);
        }
        catch (InvalidDataException exception)
        {
            throw new VhostelException($"Plik ZIP jest uszkodzony: {exception.Message}", exception);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, true);
            }
        }
    }

    /** <summary>Tolerates antivirus scanners that briefly hold freshly extracted executables.</summary> */
    private static void MoveWithRetry(string source, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(source, target);
                return;
            }
            catch (Exception exception) when (attempt < 10 && exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300 * attempt);
            }
        }
    }

    private static string Detect(Recipe recipe, string directory)
    {
        var file = Path.Combine(directory, recipe.Detect.File);
        if (!File.Exists(file))
        {
            throw new VhostelException($"W katalogu {directory} nie ma pliku {recipe.Detect.File}.");
        }

        var (exitCode, output) = recipe.Detect.Args.Count == 0 ? (0, File.ReadAllText(file)) : Execute(file, recipe.Detect.Args, directory);
        if (exitCode == DllNotFound)
        {
            throw new MissingPackageException(SystemPackage.ForBinary(file), Path.GetFileName(file));
        }

        var match = Regex.Match(output, recipe.Detect.Pattern);
        return match.Success ? match.Groups[1].Value : throw new VhostelException($"Nie udało się odczytać wersji z {file}.".Trim());
    }

    /** <summary>Fails before a large download when a required Windows package is absent.</summary> */
    private static void RequirePackages(Recipe recipe, string version)
    {
        var missing = recipe.Requires.Where(item => item.Lines.Count == 0 || item.Lines.Any(line => Matches(version, line)))
            .Select(item => SystemPackage.Get(item.Package)).FirstOrDefault(package => !package.IsInstalled());
        if (missing is not null)
        {
            throw new MissingPackageException(missing, $"{recipe.Name} {version}");
        }
    }

    private static void RequireSupported(Recipe recipe, string version)
    {
        if (!IsSupported(recipe, version))
        {
            throw new VhostelException($"{recipe.Name} {version} jest poza obsługiwanym zakresem: {recipe.Supported[0]} do {recipe.Supported[^1]}.");
        }
    }

    private static void WriteManifest(string directory, RuntimeManifest manifest) =>
        File.WriteAllText(Path.Combine(directory, ManifestName), Home.Serialize(manifest));

    /** <summary>Saves a file and returns its SHA-256 checksum.</summary> */
    public static async Task<string> DownloadAsync(Uri url, string target, Action<int>? progress = null)
    {
        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            await using (var file = File.Create(target))
            {
                await using var body = await response.Content.ReadAsStreamAsync();
                var buffer = new byte[128 * 1024];
                var (received, reported) = (0L, -1);
                for (int count; (count = await body.ReadAsync(buffer)) > 0;)
                {
                    await file.WriteAsync(buffer.AsMemory(0, count));
                    received += count;
                    var percent = response.Content.Headers.ContentLength is > 0 and var total ? (int)(received * 100 / total) : 0;
                    if (percent != reported)
                    {
                        progress?.Invoke(reported = percent);
                    }
                }
            }
        }
        catch (HttpRequestException exception)
        {
            throw new VhostelException($"Pobieranie {url} nie powiodło się: {exception.Message}", exception);
        }

        await using var written = File.OpenRead(target);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(written));
    }

    private static Uri RequireHttps(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : throw new VhostelException($"Adres źródła musi używać HTTPS: {url}");

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Vhostel/0.3");
        return client;
    }
}
