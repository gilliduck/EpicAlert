using System.Diagnostics;
using EpicAlert.App.Services;
using EpicAlert.Core.Services;

namespace EpicAlert.App;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _nextCheckItem;
    private readonly ToolStripMenuItem _freeNowMenu;
    private readonly ToolStripMenuItem _comingNextMenu;
    private readonly ToolStripMenuItem _startupItem;
    private readonly Icon _trayIcon;

    private readonly BackgroundMonitorService _monitor;
    private readonly ToastNotifier _toastNotifier;
    private readonly StateStore _stateStore;
    private readonly FileLogger _logger;
    private readonly SynchronizationContext? _uiContext;
    private bool _disposed;

    public TrayApplicationContext(
        BackgroundMonitorService monitor,
        ToastNotifier toastNotifier,
        StateStore stateStore,
        FileLogger logger,
        string iconPath)
    {
        _monitor = monitor;
        _toastNotifier = toastNotifier;
        _stateStore = stateStore;
        _logger = logger;
        _uiContext = SynchronizationContext.Current;

        _trayIcon = File.Exists(iconPath)
            ? new Icon(iconPath)
            : (Icon)SystemIcons.Application.Clone();

        _statusItem = new ToolStripMenuItem("EpicAlert — Starting...") { Enabled = false };
        _nextCheckItem = new ToolStripMenuItem("Next check: pending") { Enabled = false };

        _freeNowMenu = new ToolStripMenuItem("Free Now");
        _freeNowMenu.DropDownItems.Add(new ToolStripMenuItem("(Checking...)") { Enabled = false });

        _comingNextMenu = new ToolStripMenuItem("Coming Next");
        _comingNextMenu.DropDownItems.Add(new ToolStripMenuItem("(Checking...)") { Enabled = false });

        var checkNowItem = new ToolStripMenuItem("Check Now", null, (_, _) => _monitor.RequestImmediateCheck("tray menu"));
        var openFreeGamesItem = new ToolStripMenuItem("Open Epic Free Games", null, (_, _) => OpenFreeGamesPage());
        var testToastItem = new ToolStripMenuItem("Send Test Notification", null, (_, _) => _toastNotifier.ShowTestToast(_monitor.Locale));

        _startupItem = new ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = StartupManager.IsEnabled()
        };
        _startupItem.Click += OnStartupToggle;

        var openFolderItem = new ToolStripMenuItem("Open Logs & Settings Folder", null, (_, _) => OpenDataFolder());
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => ExitThread());

        _menu = new ContextMenuStrip();
        _menu.Items.AddRange(
        [
            _statusItem,
            _nextCheckItem,
            new ToolStripSeparator(),
            _freeNowMenu,
            _comingNextMenu,
            new ToolStripSeparator(),
            checkNowItem,
            openFreeGamesItem,
            testToastItem,
            _startupItem,
            openFolderItem,
            new ToolStripSeparator(),
            exitItem
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = TruncateTooltip("EpicAlert — Starting..."),
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenFreeGamesPage();

        _monitor.StatusUpdated += OnStatusUpdated;
        _monitor.Start();
    }

    private void OnStatusUpdated(MonitorStatus status)
    {
        if (_uiContext is not null)
        {
            _uiContext.Post(_ => ApplyStatus(status), null);
        }
        else
        {
            ApplyStatus(status);
        }
    }

    private void ApplyStatus(MonitorStatus status)
    {
        if (_disposed)
        {
            return;
        }

        if (status.IsChecking)
        {
            _statusItem.Text = $"EpicAlert — Checking ({status.Country})...";
            _notifyIcon.Text = TruncateTooltip("EpicAlert — Checking...");
            return;
        }

        var mode = status.LastDecision?.IsRapidMode == true ? "Rapid" : "Normal";
        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            _statusItem.Text = "EpicAlert — Retrying after error";
            _notifyIcon.Text = TruncateTooltip("EpicAlert — Error, retrying");
        }
        else
        {
            var count = status.LastSnapshot?.ActiveOffers.Count(o => !o.IsMysteryPlaceholder) ?? 0;
            _statusItem.Text = $"EpicAlert — {mode} Mode ({status.Country})";
            _notifyIcon.Text = TruncateTooltip($"EpicAlert ({mode}): {count} free now");
        }

        if (status.LastDecision is not null)
        {
            var nextLocal = status.LastDecision.NextCheckUtc.ToLocalTime();
            _nextCheckItem.Text = $"Next check: {nextLocal:HH:mm} ({status.LastDecision.Reason})";
        }

        RebuildFreeNowMenu(status);
        RebuildComingNextMenu(status);
    }

    private void RebuildFreeNowMenu(MonitorStatus status)
    {
        _freeNowMenu.DropDownItems.Clear();

        var active = status.LastSnapshot?.ActiveOffers;
        if (active is null || active.Count == 0)
        {
            _freeNowMenu.DropDownItems.Add(new ToolStripMenuItem("(None right now)") { Enabled = false });
            return;
        }

        foreach (var offer in active)
        {
            var endLocal = offer.EndDateUtc.ToLocalTime();
            var label = offer.IsMysteryPlaceholder
                ? $"{offer.Title} (until {endLocal:MMM d, HH:mm})"
                : $"{offer.Title} — free until {endLocal:MMM d, HH:mm}";

            var capturedLauncher = offer.LauncherUrl;
            var capturedWeb = offer.WebUrl;
            _freeNowMenu.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) =>
                StoreLauncher.OpenOffer(capturedLauncher, capturedWeb, _logger)));
        }
    }

    private void RebuildComingNextMenu(MonitorStatus status)
    {
        _comingNextMenu.DropDownItems.Clear();

        var upcoming = status.LastSnapshot?.UpcomingOffers;
        if (upcoming is null || upcoming.Count == 0)
        {
            _comingNextMenu.DropDownItems.Add(new ToolStripMenuItem("(None announced)") { Enabled = false });
            return;
        }

        foreach (var offer in upcoming)
        {
            var startLocal = offer.StartDateUtc.ToLocalTime();
            var label = $"{offer.Title} — starts {startLocal:ddd MMM d, HH:mm}";
            var capturedLauncher = offer.LauncherUrl;
            var capturedWeb = offer.WebUrl;
            _comingNextMenu.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) =>
                StoreLauncher.OpenOffer(capturedLauncher, capturedWeb, _logger)));
        }
    }

    private void OpenFreeGamesPage()
    {
        var webUrl = $"https://store.epicgames.com/{_monitor.Locale}/free-games";
        const string launcherUrl = "com.epicgames.launcher://store/free-games";
        StoreLauncher.OpenOffer(launcherUrl, webUrl, _logger);
    }

    private void OnStartupToggle(object? sender, EventArgs e)
    {
        var desired = _startupItem.Checked;
        if (!StartupManager.SetEnabled(desired, _logger))
        {
            _startupItem.Checked = StartupManager.IsEnabled();
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(_stateStore.DataDirectory);
            using var process = Process.Start(new ProcessStartInfo(_stateStore.DataDirectory)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to open data folder.", ex);
        }
    }

    private static string TruncateTooltip(string text)
    {
        // WinForms NotifyIcon.Text throws if length >= 64 characters.
        return text.Length <= 63 ? text : text[..60] + "...";
    }

    protected override void ExitThreadCore()
    {
        _disposed = true;
        _monitor.StatusUpdated -= OnStatusUpdated;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _trayIcon.Dispose();
        base.ExitThreadCore();
    }
}
