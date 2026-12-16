using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>A site that is reachable from the internet at this moment.</summary> */
public sealed record ShareSnapshot(string Domain, string Url);

/** <summary>Publishes a local site through the ngrok agent.</summary> */
public static partial class Tunnel
{
    public const string Component = "ngrok";

    private const int FirstAgentPort = 4040;
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(25);
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };

    private static string TokenFile(Home home) => Path.Combine(home.Root, "config", "ngrok.token");

    public static bool HasToken(Home home) => File.Exists(TokenFile(home));

    /** <summary>Stores the account token encrypted for the current Windows account.</summary> */
    public static void SaveToken(Home home, string token)
    {
        token = token.Trim();
        if (!TokenPattern().IsMatch(token))
        {
            throw new VhostelException("To nie wygląda na token ngrok. Skopiuj go ze strony Your Authtoken w panelu ngrok.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(TokenFile(home))!);
        File.WriteAllBytes(TokenFile(home), ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
    }

    public static string Token(Home home)
    {
        try
        {
            return HasToken(home)
                ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile(home)), null, DataProtectionScope.CurrentUser))
                : throw new VhostelException("Brakuje tokenu ngrok. Wklej go w oknie udostępniania strony albo użyj: vhostel share token");
        }
        catch (CryptographicException exception)
        {
            throw new VhostelException("Nie można odczytać zapisanego tokenu ngrok. Wklej go ponownie.", exception);
        }
    }

    /** <summary>Starts the agent and waits for the public address; the caller owns the returned process.</summary> */
    public static async Task<(ManagedProcess Process, string Url)> OpenAsync(Home home, Runtime agent, string address, int port)
    {
        var api = Ports.Allocate(address, FirstAgentPort, new HashSet<int>());
        var config = Path.Combine(home.Generated, "ngrok.yml");
        File.WriteAllText(config, Configuration(address, api));
        var log = Path.Combine(home.Logs, "ngrok.log");
        var known = File.Exists(log) ? new FileInfo(log).Length : 0;

        // The token travels in the environment, because other programs can read command lines.
        var process = new ManagedProcess(
            new ProcessSpec(Component, Path.Combine(agent.Directory, "ngrok.exe"),
                $"http http://{address}:{port} --config \"{config}\" --inspect=false --log stdout --log-format logfmt",
                home.Run, new Dictionary<string, string> { ["NGROK_AUTHTOKEN"] = Token(home) }, RestartPolicy.Never),
            log);
        try
        {
            var watch = Stopwatch.StartNew();
            while (process.IsAlive && watch.Elapsed < StartTimeout)
            {
                if (await PublicAddressAsync(address, api) is { } url)
                {
                    return (process, url);
                }

                await Task.Delay(250);
            }
        }
        catch
        {
            await process.DisposeAsync();
            throw;
        }

        var failure = process.Error;
        await process.DisposeAsync();
        throw failure != "" ? new VhostelException(failure) : new VhostelException(Explain(ReadFrom(log, known)));
    }

    public static string Configuration(string address, int api) => $"""
        version: 3
        agent:
          web_addr: {address}:{api}
          web_allow_hosts: ["{address}"]
          console_ui: false
          update_check: false
          remote_management: false

        """.ReplaceLineEndings("\n");

    /** <summary>Reads the HTTPS address from the response of the agent.</summary> */
    public static string? ParseAddress(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("tunnels").EnumerateArray()
            .Select(tunnel => tunnel.GetProperty("public_url").GetString()).FirstOrDefault(url => url?.StartsWith("https://", StringComparison.Ordinal) == true);
    }

    /** <summary>Turns the agent log into an explanation of why no tunnel was opened.</summary> */
    public static string Explain(string log)
    {
        var code = ErrorCode().Matches(log).LastOrDefault()?.Groups[1].Value;
        return code switch
        {
            "105" or "106" or "107" => Tr("ngrok odrzucił token. Skopiuj go ponownie z panelu ngrok."),
            "108" => Tr("Konto ngrok ma już uruchomioną największą dozwoloną liczbę agentów. Zamknij pozostałe i spróbuj ponownie."),
            "334" => Tr("Adres tego konta ngrok jest już używany przez inny uruchomiony tunel."),
            null => Tr("ngrok nie otworzył tunelu. Szczegóły są w dzienniku ngrok.log."),
            _ => Tr($"ngrok zgłosił błąd ERR_NGROK_{code}. Opis: https://ngrok.com/docs/errors/err_ngrok_{code}"),
        };
    }

    private static async Task<string?> PublicAddressAsync(string address, int api)
    {
        if (!Ports.IsListening(address, api))
        {
            return null;
        }

        try
        {
            return ParseAddress(await Http.GetStringAsync($"http://{address}:{api}/api/tunnels"));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    private static string ReadFrom(string file, long position)
    {
        if (!File.Exists(file))
        {
            return "";
        }

        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = position <= stream.Length ? position : 0;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_]{20,120}\z")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"ERR_NGROK_(\d+)")]
    private static partial Regex ErrorCode();
}
