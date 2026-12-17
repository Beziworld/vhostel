using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Vhostel.Core;

namespace Vhostel.App;

/** <summary>Application window with a tray icon; the interface itself is a local web page.</summary> */
internal sealed partial class MainWindow : Form
{
    private const string Origin = "https://vhostel.internal";
    private const int UseImmersiveDarkMode = 20;

    private readonly Home _home;
    private static readonly Color Background = Color.FromArgb(0x06, 0x11, 0x14);

    /** <summary>Exists only while the window is in use, because the browser engine takes most of the memory.</summary> */
    private WebView2? _view;
    private readonly System.Windows.Forms.Timer _release = new() { Interval = 20_000 };
    private Tray _tray;
    private readonly Bridge _bridge;
    private bool _exiting;
    private bool _hidden;

    public MainWindow(Home home, bool hidden)
    {
        _hidden = hidden;
        _home = home;
        _bridge = new Bridge(home, this);
        Text = "Vhostel";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        BackColor = Background;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = LogicalToDeviceUnits(new Size(1360, 860));
        MinimumSize = LogicalToDeviceUnits(new Size(940, 620));
        StartPosition = FormStartPosition.CenterScreen;
        _tray = new Tray(home, this);
        _release.Tick += (_, _) => ReleaseView();
        if (hidden)
        {
            // Messages from other threads need a window handle even before the window is shown.
            _ = Handle;
        }
    }

    /** <summary>Keeps the window hidden after sign-in; the interface loads when it is opened for the first time.</summary> */
    protected override void SetVisibleCore(bool value) => base.SetVisibleCore(value && !_hidden);

    protected override async void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        await FollowVisibilityAsync();
    }

    protected override async void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        await FollowVisibilityAsync();
    }

    /** <summary>Creates the interface for a visible window and releases it shortly after the window disappears.</summary> */
    private async Task FollowVisibilityAsync()
    {
        var visible = Visible && WindowState != FormWindowState.Minimized;
        if (_view is not null)
        {
            _view.Visible = visible;
        }

        _release.Enabled = !visible;
        if (visible && _view is null && !_exiting)
        {
            await InitialiseAsync();
        }
    }

    private void ReleaseView()
    {
        _release.Stop();
        _view?.Dispose();
        _view = null;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
    }

    public void ShowFromBackground() => BeginInvoke(() =>
    {
        _hidden = false;
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
    });

    /** <summary>Closes the window and the tray icon at the request of the installer or the uninstaller.</summary> */
    public void ExitFromBackground() => BeginInvoke(Exit);

    /** <summary>Delivers a JSON message to the page from any thread.</summary> */
    public void Post(string json)
    {
        if (!IsDisposed && IsHandleCreated)
        {
            BeginInvoke(() => _view?.CoreWebView2?.PostWebMessageAsJson(json));
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var enabled = 1;
        _ = DwmSetWindowAttribute(Handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            // Sites keep working in the background, so closing only hides the window.
            e.Cancel = true;
            Hide();
            _tray.ExplainHiding();
        }
        else if (e.CloseReason == CloseReason.WindowsShutDown)
        {
            // Databases get a moment to close their files; Windows ends slower programs on its own.
            Task.Run(() => Supervisor.StopAsync(_home)).Wait(TimeSpan.FromSeconds(4));
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Dispose();
            _release.Dispose();
            _view?.Dispose();
        }

        base.Dispose(disposing);
    }

    private async Task InitialiseAsync()
    {
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Background };
        _view = view;
        Controls.Add(view);
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_home.Run, "webview"));
            await view.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ReleaseView();
            await InstallWebViewAsync();
            return;
        }

        if (_view != view)
        {
            // The window was closed before the browser engine finished loading.
            return;
        }

        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.SetVirtualHostNameToFolderMapping("vhostel.internal", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.DenyCors);

        // The page has access to local operations, therefore no other origin may ever be loaded.
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin + "/", StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += (_, e) =>
        {
            if (e.Source.StartsWith(Origin + "/", StringComparison.Ordinal))
            {
                _ = _bridge.HandleAsync(e.WebMessageAsJson);
            }
        };
        core.Navigate(Origin + "/index.html");
    }

    /** <summary>The interface cannot offer this download itself, because it depends on the missing package.</summary> */
    private async Task InstallWebViewAsync()
    {
        var answer = MessageBox.Show(this, Tr("Okno programu wymaga pakietu Microsoft Edge WebView2. Pobrać go teraz od Microsoft?"), "Vhostel", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes)
        {
            try
            {
                await Task.Run(() => SystemPackage.Get("webview2").InstallAsync(_home));
                await InitialiseAsync();
                return;
            }
            catch (VhostelException exception)
            {
                MessageBox.Show(this, exception.Message, "Vhostel", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        Exit();
    }

    /** <summary>Rebuilds the tray menu, whose texts are fixed when it is created.</summary> */
    public void ApplyLanguage() => Invoke(() =>
    {
        _tray.Dispose();
        _tray = new Tray(_home, this);
    });

    public void Exit()
    {
        _exiting = true;
        Close();
    }

    public static void OpenExternal(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
