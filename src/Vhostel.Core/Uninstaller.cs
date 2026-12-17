using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Vhostel.Core;

/** <summary>Data removed together with the program.</summary> */
public enum Removal
{
    /** <summary>Everything stays for a later installation.</summary> */
    Nothing,

    /** <summary>Downloaded versions and temporary files, which can be downloaded again.</summary> */
    Components,

    /** <summary>Components, databases, their copies and settings.</summary> */
    Everything,
}

/** <summary>Closes the running program and reverses its changes in Windows before its files are deleted.</summary> */
public static class Uninstaller
{
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(8);

    /**
     * <summary>
     * Left next to the program after its data has been removed. Commands registered by older installers
     * run later and would create the data directory again.
     * </summary>
     */
    public static string Marker => Path.Combine(AppContext.BaseDirectory, "uninstalled.marker");

    /** <summary>Name of the event that asks the window program to close completely, including the tray icon.</summary> */
    public static string ExitEvent(Home home) => "Local\\vhostel-app-exit-" + home.Key;

    /** <summary>Stops the services and closes every program started from the installation directory.</summary> */
    public static async Task CloseAsync(Home home)
    {
        if (EventWaitHandle.TryOpenExisting(ExitEvent(home), out var exit))
        {
            using (exit)
            {
                exit.Set();
            }
        }

        try
        {
            // Databases close their files on their own before anything is ended by force.
            await Supervisor.StopAsync(home).WaitAsync(StopLimit);
        }
        catch (Exception exception) when (exception is VhostelException or TimeoutException or IOException or UnauthorizedAccessException)
        {
        }

        var clock = Stopwatch.StartNew();
        while (Running(AppContext.BaseDirectory).Count > 0 && clock.Elapsed < CloseLimit)
        {
            await Task.Delay(200);
        }

        foreach (var id in Running(AppContext.BaseDirectory))
        {
            try
            {
                using var process = Process.GetProcessById(id);
                process.Kill(true);
                await process.WaitForExitAsync().WaitAsync(CloseLimit);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception or TimeoutException)
            {
                // The process ended in the meantime or belongs to another account.
            }
        }
    }

    /** <summary>Reverses changes outside of the program directory; returns descriptions of those that failed.</summary> */
    public static List<string> RestoreWindows(Home home, bool silent)
    {
        var operations = new Operations(home);
        var problems = new List<string>();
        void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception) when (exception is VhostelException or IOException or UnauthorizedAccessException or Win32Exception or CryptographicException or InvalidOperationException)
            {
                problems.Add(exception.Message);
            }
        }

        Try(() =>
        {
            // Another installation may have its own entry under the same name.
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Operations.RunKey);
            if (run?.GetValue("Vhostel") is string command && command.Contains(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            {
                operations.SetAutostart(new AutostartMode(false, false));
            }
        });
        Try(() =>
        {
            if (LocalDns.IsRegistered(home.LoadSettings().Address, home.LoadSettings().Tld))
            {
                LocalDns.Unregister();
            }
        });
        Try(operations.ClearHosts);
        Try(() => Defender.Clear(home));
        Try(() =>
        {
            // Windows asks for confirmation in a window of its own, which is impossible without the user.
            if (!silent && Directory.GetFiles(home.Certs).Length > 0 && new Certificates(home) is var certificates && certificates.IsTrusted())
            {
                certificates.Untrust();
            }
        });
        return problems;
    }

    /**
     * <summary>
     * Removes known directories only. Sites stored below the data directory are the work of the user,
     * therefore they always stay. Returns paths that could not be removed.
     * </summary>
     */
    public static List<string> Remove(Home home, Removal removal)
    {
        var left = new List<string>();
        if (removal == Removal.Nothing)
        {
            return left;
        }

        // An unreadable site file stops the removal, because the location of its project is unknown.
        var kept = home.LoadSites().Where(site => !site.UsesProxy).Select(site => Path.TrimEndingDirectorySeparator(Path.GetFullPath(site.Path))).Append(Path.Combine(home.Root, "www")).ToList();
        List<string> targets = [home.Runtimes, Path.Combine(home.Root, "tools"), home.Generated, home.Run, home.Logs];
        if (removal == Removal.Everything)
        {
            targets.AddRange([home.Data, Path.Combine(home.Root, "backups"), home.Certs, Path.Combine(home.Root, "config"), home.Services, home.Sites,
                Path.Combine(home.Root, "recipes"), Path.Combine(home.Root, "profiles"), Path.Combine(home.Root, "templates"), Path.Combine(home.Root, "apps"), home.SettingsFile, Path.Combine(home.Root, "hosts.backup")]);
        }

        foreach (var target in targets)
        {
            Delete(target, kept, left);
        }

        if (removal == Removal.Everything && Directory.Exists(home.Root) && !Directory.EnumerateFileSystemEntries(home.Root).Any())
        {
            Directory.Delete(home.Root);
        }

        return left;
    }

    /** <summary>Programs running from a directory, without the current process and the uninstaller itself.</summary> */
    private static List<int> Running(string directory)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        var result = new List<int>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainModule?.FileName is { } file && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileName(file).StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(process.Id);
                    }
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
                {
                    // Protected system processes do not reveal their path.
                }
            }
        }

        return result;
    }

    /** <summary>Links are removed without following them, and read-only files, common in packages, are removed as well.</summary> */
    private static bool Delete(string path, List<string> kept, List<string> left)
    {
        if (!Path.Exists(path))
        {
            return true;
        }

        if (kept.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            var empty = true;
            try
            {
                foreach (var entry in Directory.GetFileSystemEntries(path))
                {
                    empty &= Delete(entry, kept, left);
                }
            }
            catch (UnauthorizedAccessException)
            {
                left.Add(path);
                return false;
            }

            if (!empty)
            {
                return false;
            }
        }

        const int attempts = 10;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }

                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    Directory.Delete(path);
                }
                else
                {
                    File.Delete(path);
                }

                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Files of a program that has just been closed are released with a delay; after several failures nothing else is worth waiting for.
                if (attempt == attempts || left.Count > 3)
                {
                    left.Add(path);
                    return false;
                }

                Thread.Sleep(300);
            }
        }
    }
}
