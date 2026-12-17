using System.Runtime.InteropServices;
using Microsoft.Win32;
using Vhostel.Core;

namespace Vhostel.App;

internal static partial class Program
{
    private const string Identity = "Vhostel";

    [STAThread]
    private static void Main(string[] args)
    {
        RegisterIdentity();
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        Native.SuppressErrorDialogs();
        var home = new Home(args is ["--home", var root, ..] ? root : null);

        UseSettings(home);
        if (args.Contains("--services"))
        {
            StartServices(home);
            if (!args.Contains("--tray"))
            {
                return;
            }
        }

        using var instance = new Mutex(true, "Local\\vhostel-app-" + home.Key, out var isFirst);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\vhostel-app-show-" + home.Key);
        if (!isFirst)
        {
            // The window that is already running brings itself to the front.
            activate.Set();
            return;
        }

        using var window = new MainWindow(home, args.Contains("--tray"));
        using var exit = new EventWaitHandle(false, EventResetMode.AutoReset, Uninstaller.ExitEvent(home));
        var closing = ThreadPool.RegisterWaitForSingleObject(exit, (_, _) => window.ExitFromBackground(), null, Timeout.Infinite, true);
        var registration = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => window.ShowFromBackground(), null, Timeout.Infinite, false);
        Application.Run(window);
        registration.Unregister(null);
        closing.Unregister(null);
    }

    /** <summary>Gives notifications the program's name and logo instead of the executable name and a generic icon.</summary> */
    private static void RegisterIdentity()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + Identity))
        {
            key.SetValue("DisplayName", "Vhostel");
            key.SetValue("IconUri", Path.Combine(AppContext.BaseDirectory, "ui", "logo.png"));
        }

        _ = SetCurrentProcessExplicitAppUserModelID(Identity);
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string identity);

    /** <summary>Failures after sign-in go to the log, because no window is visible yet.</summary> */
    private static void StartServices(Home home)
    {
        try
        {
            Task.Run(() => Supervisor.StartAsync(home, Bridge.CommandLineTool)).Wait();
        }
        catch (AggregateException exception)
        {
            using var log = new LogFile(Path.Combine(home.Logs, "vhostel.log"));
            log.Write(Tr($"Autostart nie powiódł się: {exception.InnerException?.Message}"));
        }
    }
}
