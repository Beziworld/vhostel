using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace Vhostel.Core;

/** <summary>A Microsoft package some components depend on, downloaded from the vendor on request.</summary> */
public sealed record SystemPackage(string Id, string Name, string Purpose, string Url, string Arguments, Func<bool> IsInstalled)
{
    private const int NewerVersionPresent = 1638;
    private const int RestartRequired = 3010;
    private const string WebViewClient = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    /** <summary>Oldest runtime accepted by the current PHP builds (toolset 14.44).</summary> */
    private static readonly Version RequiredRuntime = new(14, 44);

    public static IReadOnlyList<SystemPackage> All { get; } =
    [
        new("vc14", "Microsoft Visual C++ 2015-2022 x64", "PHP 7.0 i nowsze, MariaDB, MySQL",
            "https://aka.ms/vs/17/release/vc_redist.x64.exe", "/install /quiet /norestart", HasCurrentRuntime),
        new("vc2012", "Microsoft Visual C++ 2012 x64", "PHP 5.6",
            "https://download.microsoft.com/download/1/6/B/16B06F60-3B20-4FF2-B699-5E9B7962F9AE/VSU_4/vcredist_x64.exe", "/install /quiet /norestart",
            () => File.Exists(Path.Combine(Environment.SystemDirectory, "msvcr110.dll"))),
        new("webview2", "Microsoft Edge WebView2", "okno programu",
            "https://go.microsoft.com/fwlink/p/?LinkId=2124703", "/silent /install", HasWebView),
    ];

    public static SystemPackage Get(string id) =>
        All.FirstOrDefault(package => package.Id == id) ?? throw new VhostelException($"Nieznany pakiet {id}. Dostępne: {string.Join(", ", All.Select(package => package.Id))}");

    /** <summary>Selects the package that provides the C++ library a binary was linked against.</summary> */
    public static SystemPackage ForBinary(string file) =>
        Get(File.ReadAllBytes(file).AsSpan().IndexOf("MSVCR110.dll"u8) >= 0 ? "vc2012" : "vc14");

    /** <summary>Downloads the installer, verifies that Microsoft signed it and runs it elevated.</summary> */
    public async Task InstallAsync(Home home, Action<int>? progress = null)
    {
        var file = Path.Combine(home.Run, $"{Id}-{Guid.NewGuid():N}.exe");
        try
        {
            var hash = await RuntimeStore.DownloadAsync(new Uri(Url), file, progress);

            // The open handle prevents the file from being replaced between verification and launch.
            await using var pinned = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexStringLower(await SHA256.HashDataAsync(pinned)) != hash || !IsSignedByMicrosoft(file))
            {
                throw new VhostelException($"Plik {Url} nie ma ważnego podpisu Microsoft. Plik odrzucono.");
            }

            using var process = Process.Start(new ProcessStartInfo(file, Arguments) { UseShellExecute = true, Verb = "runas" })!;
            await process.WaitForExitAsync();
            if (process.ExitCode is not (0 or NewerVersionPresent or RestartRequired) && !IsInstalled())
            {
                throw new VhostelException($"Instalator pakietu {Name} zakończył się kodem {process.ExitCode}.");
            }
        }
        catch (Win32Exception exception)
        {
            throw new VhostelException($"Nie udzielono zgody administratora, pakiet {Name} nie został zainstalowany.", exception);
        }
        finally
        {
            File.Delete(file);
        }
    }

    public static bool IsSignedByMicrosoft(string file)
    {
        if (!Native.HasTrustedSignature(file))
        {
            return false;
        }

        // The replacement API does not read signatures embedded in executables.
#pragma warning disable SYSLIB0057
        using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
        return signer.GetNameInfo(X509NameType.SimpleName, false) == "Microsoft Corporation";
    }

    private static bool HasCurrentRuntime()
    {
        var file = Path.Combine(Environment.SystemDirectory, "vcruntime140.dll");
        if (!File.Exists(file))
        {
            return false;
        }

        var version = FileVersionInfo.GetVersionInfo(file);
        return new Version(version.FileMajorPart, version.FileMinorPart) >= RequiredRuntime;
    }

    private static bool HasWebView()
    {
        using var machine = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\" + WebViewClient);
        using var user = Registry.CurrentUser.OpenSubKey(@"Software\" + WebViewClient);
        return new[] { machine, user }.Any(key => key?.GetValue("pv") is string version && version is not ("" or "0.0.0.0"));
    }
}
