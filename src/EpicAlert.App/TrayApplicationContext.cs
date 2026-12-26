using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using EpicAlert.App.Services;
using EpicAlert.Core.Services;

namespace EpicAlert.App;

public sealed class TrayApplicationContext : ApplicationContext
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _nextCheckItem;
    private readonly ToolStripMenuItem _pendingAlertsItem;
    private readonly ToolStripMenuItem _freeNowMenu;
    private readonly ToolStripMenuItem _comingNextMenu;
    private readonly ToolStripMenuItem _startupItem;
    private readonly Icon _trayIcon;
    private readonly Font _regularMenuFont;
    private readonly Font _boldMenuFont;
    private readonly Control _uiInvoker;

    private readonly BackgroundMonitorService _monitor;
    private readonly PersistentAlertService _alertService;
    private readonly StateStore _stateStore;
    private readonly FileLogger _logger;
    private Icon? _badgedTrayIcon;
    private MonitorStatus? _latestStatus;
    private bool _disposed;

    public TrayApplicationContext(
        BackgroundMonitorService monitor,
        PersistentAlertService alertService,
        StateStore stateStore,
        FileLogger logger,
        string iconPath)
    {
        _monitor = monitor;
        _alertService = alertService;
        _stateStore = stateStore;
        _logger = logger;

        _uiInvoker = new Control();
        _ = _uiInvoker.Handle;

        _trayIcon = File.Exists(iconPath)
            ? new Icon(iconPath)
            : (Icon)SystemIcons.Application.Clone();

        _statusItem = new ToolStripMenuItem("EpicAlert — Starting...") { Enabled = false };
        _nextCheckItem = new ToolStripMenuItem("Next check: pending") { Enabled = false };

        _pendingAlertsItem = new ToolStripMenuItem("No Pending Alerts", null, (_, _) => _alertService.ShowPendingAlertsNow())
        {
            Enabled = false
        };
        _regularMenuFont = new Font(_pendingAlertsItem.Font, FontStyle.Regular);
        _boldMenuFont = new Font(_pendingAlertsItem.Font, FontStyle.Bold);
        _pendingAlertsItem.Font = _regularMenuFont;

        _freeNowMenu = new ToolStripMenuItem("Free Now");
        _freeNowMenu.DropDownItems.Add(new ToolStripMenuItem("(Checking...)") { Enabled = false });

        _comingNextMenu = new ToolStripMenuItem("Coming Next");
        _comingNextMenu.DropDownItems.Add(new ToolStripMenuItem("(Checking...)") { Enabled = false });

        var checkNowItem = new ToolStripMenuItem("Check Now", null, (_, _) => _monitor.RequestImmediateCheck("tray menu"));
        var openFreeGamesItem = new ToolStripMenuItem("Open Epic Free Games", null, (_, _) => OpenFreeGamesPage());
        var testAlertItem = new ToolStripMenuItem("Send Test Alert", null, (_, _) => _alertService.ShowTestAlert(_monitor.Locale));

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
            _pendingAlertsItem,
            new ToolStripSeparator(),
            _freeNowMenu,
            _comingNextMenu,
            new ToolStripSeparator(),
            checkNowItem,
            openFreeGamesItem,
            testAlertItem,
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
        _notifyIcon.MouseClick += OnNotifyIconMouseClick;
        _notifyIcon.DoubleClick += OnNotifyIconDoubleClick;

        _alertService.PendingCountChanged += OnPendingCountChanged;
        _monitor.StatusUpdated += OnStatusUpdated;

        _alertService.Start();
        ApplyPendingBadge(_alertService.PendingCount);
        _monitor.Start();
    }

    private void OnPendingCountChanged(int pendingCount)
    {
        RunOnUiThread(() => ApplyPendingBadge(pendingCount));
    }

    private void OnStatusUpdated(MonitorStatus status)
    {
        RunOnUiThread(() => ApplyStatus(status));
    }

    private void RunOnUiThread(Action action)
    {
        if (_disposed || _uiInvoker.IsDisposed || !_uiInvoker.IsHandleCreated)
        {
            return;
        }

        if (_uiInvoker.InvokeRequired)
        {
            try
            {
                _uiInvoker.BeginInvoke(action);
            }
            catch (ObjectDisposedException)
            {
                // Shutting down.
            }
            catch (InvalidOperationException)
            {
                // Handle torn down during shutdown.
            }
        }
        else
        {
            action();
        }
    }

    private void ApplyPendingBadge(int pendingCount)
    {
        if (_disposed)
        {
            return;
        }

        if (pendingCount > 0)
        {
            _pendingAlertsItem.Text = $"Show Pending Alerts ({pendingCount})";
            _pendingAlertsItem.Enabled = true;
            _pendingAlertsItem.Font = _boldMenuFont;

            var oldBadge = _badgedTrayIcon;
            _badgedTrayIcon = CreateBadgedIcon(_trayIcon, pendingCount);
            _notifyIcon.Icon = _badgedTrayIcon;
            oldBadge?.Dispose();
        }
        else
        {
            _pendingAlertsItem.Text = "No Pending Alerts";
            _pendingAlertsItem.Enabled = false;
            _pendingAlertsItem.Font = _regularMenuFont;

            _notifyIcon.Icon = _trayIcon;
            _badgedTrayIcon?.Dispose();
            _badgedTrayIcon = null;
        }

        UpdateTooltip();
    }

    private void ApplyStatus(MonitorStatus status)
    {
        if (_disposed)
        {
            return;
        }

        _latestStatus = status;

        if (status.IsChecking)
        {
            _statusItem.Text = $"EpicAlert — Checking ({status.Country})...";
            UpdateTooltip();
            return;
        }

        var mode = status.LastDecision?.IsRapidMode == true ? "Rapid" : "Normal";
        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            _statusItem.Text = "EpicAlert — Retrying after error";
        }
        else
        {
            _statusItem.Text = $"EpicAlert — {mode} Mode ({status.Country})";
        }

        if (status.LastDecision is not null)
        {
            var nextLocal = status.LastDecision.NextCheckUtc.ToLocalTime();
            _nextCheckItem.Text = $"Next check: {nextLocal:HH:mm} ({status.LastDecision.Reason})";
        }

        UpdateTooltip();
        RebuildFreeNowMenu(status);
        RebuildComingNextMenu(status);
    }

    private void UpdateTooltip()
    {
        var pending = _alertService.PendingCount;
        var pendingSuffix = pending > 0 ? $" | {pending} pending" : string.Empty;

        if (_latestStatus is null)
        {
            _notifyIcon.Text = TruncateTooltip($"EpicAlert — Starting...{pendingSuffix}");
            return;
        }

        if (_latestStatus.IsChecking)
        {
            _notifyIcon.Text = TruncateTooltip($"EpicAlert — Checking...{pendingSuffix}");
            return;
        }

        var mode = _latestStatus.LastDecision?.IsRapidMode == true ? "Rapid" : "Normal";
        if (!string.IsNullOrWhiteSpace(_latestStatus.LastError))
        {
            _notifyIcon.Text = TruncateTooltip($"EpicAlert — Error, retrying{pendingSuffix}");
            return;
        }

        var count = _latestStatus.LastSnapshot?.ActiveOffers.Count(o => !o.IsMysteryPlaceholder) ?? 0;
        _notifyIcon.Text = TruncateTooltip($"EpicAlert ({mode}): {count} free now{pendingSuffix}");
    }

    private void OnNotifyIconMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _alertService.PendingCount > 0)
        {
            _alertService.ShowPendingAlertsNow();
        }
    }

    private void OnNotifyIconDoubleClick(object? sender, EventArgs e)
    {
        if (_alertService.PendingCount > 0)
        {
            _alertService.ShowPendingAlertsNow();
        }
        else
        {
            OpenFreeGamesPage();
        }
    }

    private static Icon CreateBadgedIcon(Icon baseIcon, int count)
    {
        const int size = 32;
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            g.DrawIcon(baseIcon, new Rectangle(0, 0, size, size));

            const int badgeSize = 18;
            var badgeRect = new Rectangle(size - badgeSize, size - badgeSize, badgeSize - 1, badgeSize - 1);

            using var badgeBrush = new SolidBrush(Color.FromArgb(229, 57, 53));
            using var borderPen = new Pen(Color.White, 2f);
            g.FillEllipse(badgeBrush, badgeRect);
            g.DrawEllipse(borderPen, badgeRect);

            var label = count > 9 ? "+" : count.ToString();
            using var font = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var textBrush = new SolidBrush(Color.White);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            g.DrawString(label, font, textBrush, badgeRect, format);
        }

        var hIcon = bitmap.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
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
        _alertService.PendingCountChanged -= OnPendingCountChanged;
        _monitor.StatusUpdated -= OnStatusUpdated;
        _notifyIcon.MouseClick -= OnNotifyIconMouseClick;
        _notifyIcon.DoubleClick -= OnNotifyIconDoubleClick;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _regularMenuFont.Dispose();
        _boldMenuFont.Dispose();
        _badgedTrayIcon?.Dispose();
        _trayIcon.Dispose();
        _uiInvoker.Dispose();
        base.ExitThreadCore();
    }
}
