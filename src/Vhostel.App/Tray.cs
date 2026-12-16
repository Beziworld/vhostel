using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using Vhostel.Core;

namespace Vhostel.App;

/** <summary>Notification area icon that shows the state of the services and offers the most common commands.</summary> */
internal sealed partial class Tray : IDisposable
{
    private const int MaxSites = 12;

    private enum Status { Stopped, Starting, Running, Failed }

    private readonly Home _home;
    private readonly MainWindow _window;
    private readonly NotifyIcon _icon = new();
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5000 };
    private readonly Dictionary<Status, Icon> _icons = [];
    private readonly ToolStripMenuItem _state = new() { Enabled = false };
    private readonly ToolStripMenuItem _sites = new(Tr("Otwórz stronę"));
    private readonly ToolStripMenuItem _start;
    private readonly ToolStripMenuItem _restart;
    private readonly ToolStripMenuItem _stop;
    private bool _busy;
    private bool _refreshing;

    public Tray(Home home, MainWindow window)
    {
        _home = home;
        _window = window;
        _start = Command(Tr("Uruchom usługi"), () => Supervisor.StartAsync(home, Bridge.CommandLineTool));
        _restart = Command(Tr("Uruchom usługi ponownie"), async () =>
        {
            await Supervisor.StopAsync(home);
            await Supervisor.StartAsync(home, Bridge.CommandLineTool);
        });
        _stop = Command(Tr("Zatrzymaj usługi"), () => Supervisor.StopAsync(home));

        var open = new ToolStripMenuItem(Tr("Otwórz Vhostel"), null, (_, _) => window.ShowFromBackground());
        open.Font = new Font(open.Font, FontStyle.Bold);
        _menu.Items.AddRange(
        [
            _state, new ToolStripSeparator(), open, _sites, new ToolStripSeparator(), _start, _restart, _stop, new ToolStripSeparator(),
            new ToolStripMenuItem(Tr("Zakończ, usługi działają dalej"), null, (_, _) => window.Exit()),
            new ToolStripMenuItem(Tr("Zakończ i zatrzymaj usługi"), null, async (_, _) =>
            {
                if (await RunAsync(() => Supervisor.StopAsync(home)))
                {
                    window.Exit();
                }
            }),
        ]);
        _menu.Opening += (_, _) => _ = RefreshAsync();

        _icon.ContextMenuStrip = _menu;
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                window.ShowFromBackground();
            }
        };
        _icon.BalloonTipClicked += (_, _) => window.ShowFromBackground();
        Show(Status.Stopped, Tr("sprawdzam stan"), []);
        _icon.Visible = true;
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    /** <summary>Explains once per installation that closing the window does not end the program.</summary> */
    public void ExplainHiding()
    {
        var marker = Path.Combine(_home.Run, "tray-explained");
        if (!File.Exists(marker))
        {
            File.WriteAllText(marker, "");
            _icon.ShowBalloonTip(5000, Tr("Vhostel działa dalej"), Tr("Okno jest schowane. Kliknij tę ikonę, aby je otworzyć, albo prawym przyciskiem, aby zakończyć program."), ToolTipIcon.None);
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        // Without hiding, Windows keeps a dead icon until the pointer moves over it.
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        foreach (var icon in _icons.Values)
        {
            _ = DestroyIcon(icon.Handle);
            icon.Dispose();
        }
    }

    private ToolStripMenuItem Command(string text, Func<Task> action) => new(text, null, async (_, _) => await RunAsync(action));

    private async Task<bool> RunAsync(Func<Task> action)
    {
        if (_busy)
        {
            return false;
        }

        _busy = true;
        Show(Status.Starting, Tr("pracuję"), []);
        try
        {
            await Task.Run(action);
            return true;
        }
        catch (VhostelException exception)
        {
            _icon.ShowBalloonTip(5000, "Vhostel", exception.Message, ToolTipIcon.Error);
            return false;
        }
        finally
        {
            _busy = false;
            await RefreshAsync();
        }
    }

    private async Task RefreshAsync()
    {
        if (_busy || _refreshing || _window.IsDisposed)
        {
            return;
        }

        _refreshing = true;
        try
        {
            var snapshot = await Task.Run(async () =>
                Supervisor.IsRunning(_home) && await ControlPipe.SendAsync(_home, "snapshot", wait: false) is { } text ? JsonSerializer.Deserialize<Snapshot>(text) : null);
            if (!_busy && !_window.IsDisposed)
            {
                Show(snapshot);
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or VhostelException)
        {
            // The supervisor ended during the query; the next refresh reports the final state.
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Show(Snapshot? snapshot)
    {
        if (snapshot is null)
        {
            Show(Status.Stopped, Tr("usługi zatrzymane"), []);
            return;
        }

        var failed = snapshot.Processes.Where(process => process.State is "failed" or "waiting").Select(process => process.Name).ToList();
        if (failed.Count > 0 || snapshot.Problems.Count > 0)
        {
            Show(Status.Failed, failed.Count > 0 ? Tr($"problem: {string.Join(", ", failed)}") : Tr($"problemy: {snapshot.Problems.Count}"), snapshot.Sites);
        }
        else if (snapshot.Processes.Exists(process => process.State == "starting"))
        {
            Show(Status.Starting, Tr("usługi startują"), snapshot.Sites);
        }
        else
        {
            var services = snapshot.Processes.Count(process => process is { Kind: "service", State: "running" });
            Show(Status.Running, Tr($"działa, strony: {snapshot.Sites.Count}, usługi: {services}"), snapshot.Sites);
        }
    }

    private void Show(Status status, string description, List<SiteSnapshot> sites)
    {
        _icon.Icon = IconFor(status);
        var text = "Vhostel: " + description;
        // Windows limits the tooltip to 127 characters.
        _icon.Text = text.Length > 127 ? text[..126] + "…" : text;
        _state.Text = char.ToUpperInvariant(description[0]) + description[1..];
        _start.Visible = status == Status.Stopped;
        _restart.Visible = _stop.Visible = status != Status.Stopped;
        _start.Enabled = _restart.Enabled = _stop.Enabled = !_busy;
        ShowSites(sites);
    }

    private void ShowSites(List<SiteSnapshot> sites)
    {
        _sites.Visible = sites.Count > 0;
        if (_sites.DropDownItems.Cast<ToolStripItem>().Select(item => item.Text).SequenceEqual(sites.Take(MaxSites).Select(site => site.Domain)))
        {
            return;
        }

        _sites.DropDownItems.Clear();
        foreach (var site in sites.Take(MaxSites))
        {
            _sites.DropDownItems.Add(site.Domain, null, (_, _) =>
                MainWindow.OpenExternal(new Operations(_home).MissingHosts().Contains(site.Domain) ? site.DirectUrl : site.Url));
        }
    }

    /** <summary>Draws the program icon in the size used by the taskbar, with a coloured dot describing the state.</summary> */
    private Icon IconFor(Status status)
    {
        if (_icons.TryGetValue(status, out var known))
        {
            return known;
        }

        var size = SystemInformation.SmallIconSize;
        using var program = Icon.ExtractIcon(Environment.ProcessPath!, 0, size.Width) ?? SystemIcons.Application;
        using var source = program.ToBitmap();
        using var image = new Bitmap(size.Width, size.Height);
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var area = new Rectangle(Point.Empty, size);
            if (status == Status.Stopped)
            {
                ControlPaint.DrawImageDisabled(graphics, source, 0, 0, Color.Transparent);
            }
            else
            {
                graphics.DrawImage(source, area);
                var dot = size.Width * 0.5f;
                var place = new RectangleF(size.Width - dot, size.Height - dot, dot - 0.5f, dot - 0.5f);
                using var fill = new SolidBrush(status switch
                {
                    Status.Running => Color.FromArgb(0x34, 0xD3, 0x5E),
                    Status.Starting => Color.FromArgb(0xFF, 0xB0, 0x20),
                    _ => Color.FromArgb(0xF0, 0x3E, 0x3E),
                });
                using var edge = new Pen(Color.FromArgb(0x0B, 0x16, 0x1A), Math.Max(1, size.Width / 14f));
                graphics.FillEllipse(fill, place);
                graphics.DrawEllipse(edge, place);
            }
        }

        return _icons[status] = Icon.FromHandle(image.GetHicon());
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}
