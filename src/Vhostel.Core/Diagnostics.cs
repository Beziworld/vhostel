using Microsoft.Win32;

namespace Vhostel.Core;

/** <summary>Result of one check. Status is ok, info, warning or error; Fix names an action offered by the interface.</summary> */
public sealed record DiagnosticItem(string Id, string Status, string Title, string Detail, string Fix = "");

/** <summary>Checks the computer and the environment for the usual reasons why local sites do not work.</summary> */
public static class Diagnostics
{
    private const string Ok = "ok";
    private const string Info = "info";
    private const string Warning = "warning";
    private const string Error = "error";
    private const long LowSpace = 5L * 1024 * 1024 * 1024;

    public static async Task<List<DiagnosticItem>> RunAsync(Home home)
    {
        var items = new List<DiagnosticItem>();
        Settings settings;
        try
        {
            settings = home.LoadSettings();
            _ = home.LoadSites();
        }
        catch (VhostelException exception)
        {
            return [new DiagnosticItem("settings", Error, Tr("Pliki ustawień"), exception.Message)];
        }

        var response = await ControlPipe.SendAsync(home, "snapshot");
        var snapshot = response is null ? null : System.Text.Json.JsonSerializer.Deserialize<Snapshot>(response);
        items.Add(snapshot is null
            ? new DiagnosticItem("supervisor", Warning, Tr("Usługi Vhostela"), Tr("Nie działają. Uruchom je przyciskiem na Pulpicie."), "start")
            : new DiagnosticItem("supervisor", Ok, Tr("Usługi Vhostela"), Tr("działa")));
        items.AddRange((snapshot?.Problems ?? []).Select(problem => new DiagnosticItem("problem", Error, Tr("Problem"), problem)));
        items.AddRange((snapshot?.Processes ?? []).Where(process => process.State == "failed").Select(process =>
            new DiagnosticItem("process", Error, process.Name, process.Error == "" ? Tr("Proces kończy się zaraz po starcie. Przyczyna jest w dzienniku.") : process.Error)));
        items.AddRange(WebPorts(settings, snapshot));
        items.AddRange(Packages());
        items.AddRange(await Task.Run(() => Runtimes(home)));
        items.Add(Names(home, settings));
        if (home.LoadSites().Any(site => site is { Https: true, Enabled: true }))
        {
            items.Add(new Certificates(home).IsTrusted()
                ? new DiagnosticItem("certificate", Ok, Tr("Lokalny HTTPS"), Tr("Certyfikat jest zaufany."))
                : new DiagnosticItem("certificate", Warning, Tr("Lokalny HTTPS"), Tr("Przeglądarka pokaże ostrzeżenie, bo Windows nie ufa jeszcze lokalnemu certyfikatowi."), "trust"));
        }

        items.Add(Disk(home));
        items.Add(LongPaths());
        items.Add(Antivirus(home));
        return items;
    }

    private static IEnumerable<DiagnosticItem> WebPorts(Settings settings, Snapshot? snapshot)
    {
        foreach (var port in new[] { settings.HttpPort, settings.HttpsPort })
        {
            var title = Tr($"Port {port}");
            if (Ports.IsFree(settings.Address, port))
            {
                yield return new DiagnosticItem("port", Ok, title, Tr("wolny"));
            }
            else if (snapshot?.Web == true && Ports.IsListening(settings.Address, port))
            {
                yield return new DiagnosticItem("port", Ok, title, Tr("używa go Vhostel"));
            }
            else
            {
                yield return new DiagnosticItem("port", Warning, title, Tr($"Zajmuje go {Ports.Owner(port)}. Strony działają wtedy na porcie zapasowym, widocznym w adresie."));
            }
        }
    }

    private static IEnumerable<DiagnosticItem> Packages() => SystemPackage.All.Where(package => !package.IsInstalled())
        .Select(package => new DiagnosticItem("package", Warning, package.Name, Tr($"Brakuje pakietu. Potrzebują go: {Tr(package.Purpose)}."), "package:" + package.Id));

    /** <summary>Starts every PHP version once, which reveals missing libraries and damaged files.</summary> */
    private static IEnumerable<DiagnosticItem> Runtimes(Home home)
    {
        var store = new RuntimeStore(home);
        var versions = store.List("php");
        if (versions.Count == 0 || store.List("nginx").Count == 0)
        {
            yield return new DiagnosticItem("runtime", Error, "nginx, PHP", Tr("Pobierz nginx i co najmniej jedną wersję PHP."), "versions");
        }

        foreach (var php in versions)
        {
            string failure;
            try
            {
                var (code, output) = RuntimeStore.Execute(Path.Combine(php.Directory, "php.exe"), ["-n", "-v"], php.Directory);
                failure = code == 0 ? "" : Tr($"Program zakończył się kodem {code}. {output}");
            }
            catch (Exception exception) when (exception is VhostelException or System.ComponentModel.Win32Exception)
            {
                failure = exception.Message;
            }

            yield return new DiagnosticItem("runtime", failure == "" ? Ok : Error, $"PHP {php.Version}", failure == "" ? Tr("uruchamia się poprawnie") : failure);
        }
    }

    private static DiagnosticItem Names(Home home, Settings settings)
    {
        var title = Tr("Adresy stron");
        var missing = new Operations(home).MissingHosts();
        return missing.Count > 0
            ? new DiagnosticItem("names", Warning, title, Tr($"Windows nie zna jeszcze: {string.Join(", ", missing)}"), "hosts")
            : new DiagnosticItem("names", Ok, title, LocalDns.IsRegistered(settings.Address, settings.Tld) ? Tr($"Każda domena .{settings.Tld} działa od razu.") : Tr("Wszystkie domeny są w pliku hosts."));
    }

    private static DiagnosticItem Disk(Home home)
    {
        var drive = new DriveInfo(Path.GetPathRoot(home.Root)!);
        var free = $"{drive.AvailableFreeSpace / (1024.0 * 1024 * 1024):0.0} GB";
        return new DiagnosticItem("disk", drive.AvailableFreeSpace < LowSpace ? Warning : Ok, Tr($"Dysk {drive.Name}"), Tr($"Wolne miejsce: {free}"));
    }

    private static DiagnosticItem LongPaths()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
        return key?.GetValue("LongPathsEnabled") is 1
            ? new DiagnosticItem("paths", Ok, Tr("Długie ścieżki plików"), Tr("włączone"))
            : new DiagnosticItem("paths", Info, Tr("Długie ścieżki plików"), Tr("Windows ogranicza ścieżki do 260 znaków. Przy błędach Composera albo npm trzymaj projekty blisko początku dysku."));
    }

    private static DiagnosticItem Antivirus(Home home)
    {
        var excluded = Defender.Excluded(home);
        var complete = Defender.Proposed(home).All(path => excluded.Contains(path, StringComparer.OrdinalIgnoreCase));
        return new DiagnosticItem("defender", complete ? Ok : Info, "Windows Defender", complete
            ? Tr("Katalogi Vhostela i stron są wyłączone ze skanowania.")
            : Tr("Skanuje każdy odczytywany plik PHP, co spowalnia duże projekty. Możesz wyłączyć z niego katalogi Vhostela i stron."), complete ? "" : "defender");
    }
}
