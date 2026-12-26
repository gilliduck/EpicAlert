using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using EpicAlert.Core.Models;
using Microsoft.Win32;

namespace EpicAlert.App.UI;

public sealed class PersistentAlertForm : Form
{
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TOPMOST = 0x00000008;

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private static readonly (string Label, TimeSpan Duration)[] SnoozeOptions =
    [
        ("Snooze 1 hour", TimeSpan.FromHours(1)),
        ("Snooze 4 hours", TimeSpan.FromHours(4)),
        ("Snooze 12 hours", TimeSpan.FromHours(12))
    ];

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly Icon _appIcon;
    private readonly bool _ownsAppIcon;
    private readonly Font _headerTitleFont;
    private readonly Font _headerSubtitleFont;
    private readonly Font _footerLinkFont;
    private readonly Font _footerButtonFont;
    private readonly Panel _headerPanel;
    private readonly PictureBox _headerIconBox;
    private readonly Label _headerTitleLabel;
    private readonly Label _headerSubtitleLabel;
    private readonly Panel _cardsHost;
    private readonly Panel _footerPanel;
    private readonly LinkLabel _allFreeGamesLink;
    private readonly Button _snoozeAllButton;
    private readonly Button _dismissAllButton;
    private readonly ContextMenuStrip _snoozeAllMenu;
    private readonly List<IDisposable> _cardResources = [];

    private IReadOnlyList<PendingAlert> _currentAlerts = [];
    private ThemePalette _palette;
    private bool _isDisposed;

    public event Action<PendingAlert>? ClaimRequested;
    public event Action<PendingAlert, TimeSpan>? SnoozeRequested;
    public event Action<PendingAlert>? DismissRequested;
    public event Action<TimeSpan>? SnoozeAllRequested;
    public event Action? DismissAllRequested;
    public event Action? OpenAllFreeGamesRequested;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
            return cp;
        }
    }

    public PersistentAlertForm(string iconPath)
    {
        if (File.Exists(iconPath))
        {
            _appIcon = new Icon(iconPath);
            _ownsAppIcon = true;
        }
        else
        {
            _appIcon = (Icon)SystemIcons.Application.Clone();
            _ownsAppIcon = true;
        }

        _headerTitleFont = new Font("Segoe UI Semibold", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
        _headerSubtitleFont = new Font("Segoe UI", 8f, FontStyle.Regular, GraphicsUnit.Point);
        _footerLinkFont = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        _footerButtonFont = new Font("Segoe UI Semibold", 8.25f, FontStyle.Regular, GraphicsUnit.Point);

        _palette = DetectPalette();

        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = false;
        Text = "EpicAlert";
        Icon = _appIcon;

        _headerPanel = new Panel { Dock = DockStyle.Top };
        _headerIconBox = new PictureBox
        {
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = _appIcon.ToBitmap()
        };
        _headerTitleLabel = new Label
        {
            AutoSize = false,
            Font = _headerTitleFont,
            Text = "Free on Epic Games",
            TextAlign = ContentAlignment.MiddleLeft
        };
        _headerSubtitleLabel = new Label
        {
            AutoSize = false,
            Font = _headerSubtitleFont,
            Text = "Stays visible until claimed or dismissed",
            TextAlign = ContentAlignment.MiddleLeft
        };
        _headerPanel.Controls.AddRange([_headerIconBox, _headerTitleLabel, _headerSubtitleLabel]);

        _cardsHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true
        };

        _footerPanel = new Panel { Dock = DockStyle.Bottom };
        _allFreeGamesLink = new LinkLabel
        {
            AutoSize = true,
            Font = _footerLinkFont,
            Text = "All Free Games",
            LinkBehavior = LinkBehavior.HoverUnderline
        };
        _allFreeGamesLink.LinkClicked += (_, _) => OpenAllFreeGamesRequested?.Invoke();

        _snoozeAllMenu = new ContextMenuStrip();
        foreach (var (label, duration) in SnoozeOptions)
        {
            var capturedDuration = duration;
            _snoozeAllMenu.Items.Add(new ToolStripMenuItem(label, null, (_, _) => SnoozeAllRequested?.Invoke(capturedDuration)));
        }

        _snoozeAllButton = CreateFlatButton("Snooze All \u25BE");
        _snoozeAllButton.Font = _footerButtonFont;
        _snoozeAllButton.Click += (_, _) => OpenMenuAtButton(_snoozeAllButton, _snoozeAllMenu);

        _dismissAllButton = CreateFlatButton("Dismiss All");
        _dismissAllButton.Font = _footerButtonFont;
        _dismissAllButton.Click += (_, _) => DismissAllRequested?.Invoke();

        _footerPanel.Controls.AddRange([_allFreeGamesLink, _snoozeAllButton, _dismissAllButton]);

        Controls.Add(_cardsHost);
        Controls.Add(_footerPanel);
        Controls.Add(_headerPanel);

        ApplyThemeToChrome();
        LayoutChrome();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void SetAlerts(IReadOnlyList<PendingAlert> alerts)
    {
        ArgumentNullException.ThrowIfNull(alerts);

        _currentAlerts = alerts.ToList();
        RebuildCards();
        ApplyThemeToChrome();
        LayoutChrome();
        PositionBottomRight();
        Invalidate();
    }

    public void ShowWithoutStealingFocus()
    {
        if (_isDisposed || IsDisposed)
        {
            return;
        }

        if (!IsHandleCreated)
        {
            _ = Handle;
        }

        PositionBottomRight();
        ShowWindow(Handle, SW_SHOWNOACTIVATE);
        SetWindowPos(Handle, HWND_TOPMOST, Left, Top, Width, Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public void PositionBottomRight()
    {
        var workingArea = (Screen.PrimaryScreen ?? Screen.AllScreens.FirstOrDefault())?.WorkingArea
            ?? new Rectangle(0, 0, 1280, 720);
        var margin = ScalePx(16);
        var x = Math.Max(workingArea.Left, workingArea.Right - Width - margin);
        var y = Math.Max(workingArea.Top, workingArea.Bottom - Height - margin);
        Location = new Point(x, y);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyRoundedCorners();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RebuildCards();
        LayoutChrome();
        PositionBottomRight();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(_palette.Border, 1f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private void ApplyRoundedCorners()
    {
        try
        {
            var preference = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch
        {
            // Ignore on older OS versions without DWM rounded corner support.
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_isDisposed || IsDisposed)
        {
            return;
        }

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(() =>
                {
                    if (_isDisposed || IsDisposed)
                    {
                        return;
                    }

                    _palette = DetectPalette();
                    RebuildCards();
                    ApplyThemeToChrome();
                    LayoutChrome();
                    Invalidate();
                });
            }
        }
    }

    private void RebuildCards()
    {
        _cardsHost.SuspendLayout();
        try
        {
            foreach (Control child in _cardsHost.Controls)
            {
                child.Dispose();
            }

            _cardsHost.Controls.Clear();
            DisposeCardResources();

            var width = ScalePx(420);
            var pad = ScalePx(12);
            var cardGap = ScalePx(8);
            var cardInnerWidth = width - (pad * 2) - (_currentAlerts.Count > 2 ? SystemInformation.VerticalScrollBarWidth : 0);
            var y = pad;

            foreach (var alert in _currentAlerts)
            {
                var card = BuildCard(alert, cardInnerWidth);
                card.Location = new Point(pad, y);
                _cardsHost.Controls.Add(card);
                y += card.Height + cardGap;
            }

            var contentHeight = _currentAlerts.Count > 0 ? y - cardGap + pad : ScalePx(64);
            var workingArea = (Screen.PrimaryScreen ?? Screen.AllScreens.FirstOrDefault())?.WorkingArea
                ?? new Rectangle(0, 0, 1280, 720);

            var headerHeight = ScalePx(54);
            var footerHeight = ScalePx(42);
            var maxTotalHeight = Math.Min(ScalePx(560), Math.Max(headerHeight + footerHeight + ScalePx(140), workingArea.Height - ScalePx(48)));
            var desiredTotalHeight = headerHeight + contentHeight + footerHeight;

            Width = width;
            Height = Math.Min(desiredTotalHeight, maxTotalHeight);
        }
        finally
        {
            _cardsHost.ResumeLayout(performLayout: true);
        }
    }

    private Panel BuildCard(PendingAlert alert, int cardWidth)
    {
        var pad = ScalePx(10);
        var thumbW = ScalePx(120);
        var thumbH = ScalePx(68);
        var textX = pad + thumbW + ScalePx(10);
        var textW = Math.Max(ScalePx(120), cardWidth - textX - pad);

        var titleFont = new Font("Segoe UI Semibold", 10f, FontStyle.Regular, GraphicsUnit.Point);
        var metaFont = new Font("Segoe UI Semibold", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        var descFont = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        var buttonFont = new Font("Segoe UI Semibold", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        _cardResources.AddRange([titleFont, metaFont, descFont, buttonFont]);

        var card = new Panel
        {
            Width = cardWidth,
            BackColor = _palette.CardBackground,
            Padding = new Padding(1)
        };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(_palette.CardBorder, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };

        var thumbBox = new PictureBox
        {
            Location = new Point(pad, pad),
            Size = new Size(thumbW, thumbH),
            BackColor = _palette.ThumbnailBackground,
            SizeMode = PictureBoxSizeMode.Zoom
        };

        var loadedImage = TryLoadImageSafe(alert.LocalImagePath);
        if (loadedImage is not null)
        {
            _cardResources.Add(loadedImage);
            thumbBox.Image = loadedImage;
            thumbBox.SizeMode = PictureBoxSizeMode.Zoom;
        }
        else
        {
            var fallback = CreateFallbackThumbnail();
            _cardResources.Add(fallback);
            thumbBox.Image = fallback;
            thumbBox.SizeMode = PictureBoxSizeMode.CenterImage;
        }

        var titleLabel = new Label
        {
            Location = new Point(textX, pad - ScalePx(2)),
            Size = new Size(textW, ScalePx(22)),
            Font = titleFont,
            ForeColor = _palette.PrimaryText,
            AutoEllipsis = true,
            Text = alert.Title
        };

        var metaLabel = new Label
        {
            Location = new Point(textX, pad + ScalePx(20)),
            Size = new Size(textW, ScalePx(18)),
            Font = metaFont,
            ForeColor = _palette.AccentText,
            AutoEllipsis = true,
            Text = FormatCountdownLine(alert, DateTimeOffset.UtcNow)
        };

        var descText = string.IsNullOrWhiteSpace(alert.Description)
            ? "Available for free on the Epic Games Store."
            : Truncate(alert.Description, 120);

        var descLabel = new Label
        {
            Location = new Point(textX, pad + ScalePx(39)),
            Size = new Size(textW, ScalePx(34)),
            Font = descFont,
            ForeColor = _palette.SecondaryText,
            AutoEllipsis = true,
            Text = descText
        };

        var actionsY = pad + Math.Max(thumbH, ScalePx(73)) + ScalePx(10);
        var btnH = ScalePx(28);
        var btnGap = ScalePx(6);

        var claimButton = CreateAccentButton("Claim Free Game");
        claimButton.Font = buttonFont;
        claimButton.Location = new Point(pad, actionsY);
        claimButton.Size = new Size(ScalePx(134), btnH);
        claimButton.Click += (_, _) => ClaimRequested?.Invoke(alert);

        var snoozeMenu = new ContextMenuStrip();
        _cardResources.Add(snoozeMenu);
        foreach (var (label, duration) in SnoozeOptions)
        {
            var capturedDuration = duration;
            snoozeMenu.Items.Add(new ToolStripMenuItem(label, null, (_, _) => SnoozeRequested?.Invoke(alert, capturedDuration)));
        }

        var snoozeButton = CreateFlatButton("Snooze \u25BE");
        snoozeButton.Font = buttonFont;
        snoozeButton.Location = new Point(claimButton.Right + btnGap, actionsY);
        snoozeButton.Size = new Size(ScalePx(84), btnH);
        snoozeButton.Click += (_, _) => OpenMenuAtButton(snoozeButton, snoozeMenu);

        var dismissButton = CreateFlatButton("Dismiss");
        dismissButton.Font = buttonFont;
        dismissButton.Location = new Point(snoozeButton.Right + btnGap, actionsY);
        dismissButton.Size = new Size(Math.Max(ScalePx(68), cardWidth - pad - (snoozeButton.Right + btnGap)), btnH);
        dismissButton.Click += (_, _) => DismissRequested?.Invoke(alert);

        card.Controls.AddRange([thumbBox, titleLabel, metaLabel, descLabel, claimButton, snoozeButton, dismissButton]);
        card.Height = actionsY + btnH + pad;
        return card;
    }

    private void ApplyThemeToChrome()
    {
        BackColor = _palette.WindowBackground;

        _headerPanel.BackColor = _palette.HeaderBackground;
        _headerTitleLabel.ForeColor = _palette.PrimaryText;
        _headerSubtitleLabel.ForeColor = _palette.SecondaryText;

        _cardsHost.BackColor = _palette.WindowBackground;

        _footerPanel.BackColor = _palette.HeaderBackground;
        _allFreeGamesLink.LinkColor = _palette.AccentText;
        _allFreeGamesLink.ActiveLinkColor = _palette.AccentHover;
        _allFreeGamesLink.VisitedLinkColor = _palette.AccentText;

        StyleFlatButton(_snoozeAllButton);
        StyleFlatButton(_dismissAllButton);

        var titleCountSuffix = _currentAlerts.Count > 1 ? $" ({_currentAlerts.Count})" : string.Empty;
        _headerTitleLabel.Text = $"Free on Epic Games{titleCountSuffix}";

        var showBulk = _currentAlerts.Count > 1;
        _snoozeAllButton.Visible = showBulk;
        _dismissAllButton.Visible = showBulk;
    }

    private void LayoutChrome()
    {
        var pad = ScalePx(12);
        var headerHeight = ScalePx(54);
        var footerHeight = ScalePx(42);

        _headerPanel.Height = headerHeight;
        _headerIconBox.Location = new Point(pad, ScalePx(13));
        _headerIconBox.Size = new Size(ScalePx(28), ScalePx(28));

        _headerTitleLabel.Location = new Point(_headerIconBox.Right + ScalePx(10), ScalePx(8));
        _headerTitleLabel.Size = new Size(Width - _headerIconBox.Right - pad - ScalePx(10), ScalePx(20));

        _headerSubtitleLabel.Location = new Point(_headerTitleLabel.Left, ScalePx(28));
        _headerSubtitleLabel.Size = new Size(_headerTitleLabel.Width, ScalePx(18));

        _footerPanel.Height = footerHeight;
        _allFreeGamesLink.Location = new Point(pad, (footerHeight - _allFreeGamesLink.PreferredHeight) / 2);

        var btnH = ScalePx(26);
        var btnY = (footerHeight - btnH) / 2;
        _dismissAllButton.Size = new Size(ScalePx(82), btnH);
        _dismissAllButton.Location = new Point(Width - pad - _dismissAllButton.Width, btnY);
        _snoozeAllButton.Size = new Size(ScalePx(88), btnH);
        _snoozeAllButton.Location = new Point(_dismissAllButton.Left - ScalePx(6) - _snoozeAllButton.Width, btnY);
    }

    private void OpenMenuAtButton(Button button, ContextMenuStrip menu)
    {
        if (IsHandleCreated)
        {
            SetForegroundWindow(Handle);
        }

        menu.Show(button, new Point(0, button.Height));
    }

    private Button CreateAccentButton(string text)
    {
        var button = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            BackColor = _palette.AccentButtonBackground,
            ForeColor = Color.White,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = _palette.AccentHover;
        return button;
    }

    private Button CreateFlatButton(string text)
    {
        var button = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        StyleFlatButton(button);
        return button;
    }

    private void StyleFlatButton(Button button)
    {
        button.BackColor = _palette.SecondaryButtonBackground;
        button.ForeColor = _palette.PrimaryText;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = _palette.CardBorder;
        button.FlatAppearance.MouseOverBackColor = _palette.SecondaryButtonHover;
    }

    private Image? TryLoadImageSafe(string? localImagePath)
    {
        if (string.IsNullOrWhiteSpace(localImagePath) || !File.Exists(localImagePath))
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(localImagePath);
            using var ms = new MemoryStream(bytes);
            using var decoded = Image.FromStream(ms);
            return new Bitmap(decoded);
        }
        catch
        {
            return null;
        }
    }

    private Bitmap CreateFallbackThumbnail()
    {
        var bmp = new Bitmap(ScalePx(36), ScalePx(36));
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using var iconBmp = _appIcon.ToBitmap();
        g.DrawImage(iconBmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
        return bmp;
    }

    private static string FormatCountdownLine(PendingAlert alert, DateTimeOffset nowUtc)
    {
        var remaining = alert.EndDateUtc.ToUniversalTime() - nowUtc.ToUniversalTime();
        var localEnd = alert.EndDateUtc.ToLocalTime();

        string remainingText;
        if (remaining <= TimeSpan.Zero)
        {
            remainingText = "Ending now";
        }
        else if (remaining.TotalDays >= 2)
        {
            remainingText = $"{(int)remaining.TotalDays}d {remaining.Hours}h left";
        }
        else if (remaining.TotalHours >= 1)
        {
            remainingText = $"{(int)remaining.TotalHours}h {remaining.Minutes}m left";
        }
        else
        {
            remainingText = $"{Math.Max(1, remaining.Minutes)}m left";
        }

        var pricePrefix = string.IsNullOrWhiteSpace(alert.OriginalPriceFormatted)
            ? "FREE"
            : $"{alert.OriginalPriceFormatted} \u2192 FREE";

        return $"{pricePrefix} | {remainingText} (ends {localEnd:ddd h:mm tt})";
    }

    private static string Truncate(string text, int maxLength)
    {
        var singleLine = text.ReplaceLineEndings(" ").Trim();
        return singleLine.Length <= maxLength ? singleLine : singleLine[..(maxLength - 3)].TrimEnd() + "...";
    }

    private int ScalePx(int logicalPx)
    {
        var dpi = IsHandleCreated ? DeviceDpi : 96;
        return (int)Math.Round(logicalPx * (dpi / 96.0));
    }

    private void DisposeCardResources()
    {
        foreach (var resource in _cardResources)
        {
            resource.Dispose();
        }

        _cardResources.Clear();
    }

    private static ThemePalette DetectPalette()
    {
        var useLight = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            if (key?.GetValue("AppsUseLightTheme") is int intVal)
            {
                useLight = intVal != 0;
            }
        }
        catch
        {
            // Default to dark mode.
        }

        return useLight ? ThemePalette.Light : ThemePalette.Dark;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isDisposed)
        {
            _isDisposed = true;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            DisposeCardResources();
            _headerIconBox.Image?.Dispose();
            _headerTitleFont.Dispose();
            _headerSubtitleFont.Dispose();
            _footerLinkFont.Dispose();
            _footerButtonFont.Dispose();
            _snoozeAllMenu.Dispose();
            if (_ownsAppIcon)
            {
                _appIcon.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    private sealed record ThemePalette(
        Color WindowBackground,
        Color HeaderBackground,
        Color CardBackground,
        Color ThumbnailBackground,
        Color Border,
        Color CardBorder,
        Color PrimaryText,
        Color SecondaryText,
        Color AccentText,
        Color AccentButtonBackground,
        Color AccentHover,
        Color SecondaryButtonBackground,
        Color SecondaryButtonHover)
    {
        public static ThemePalette Dark { get; } = new(
            WindowBackground: Color.FromArgb(24, 26, 32),
            HeaderBackground: Color.FromArgb(31, 34, 42),
            CardBackground: Color.FromArgb(35, 39, 49),
            ThumbnailBackground: Color.FromArgb(18, 20, 25),
            Border: Color.FromArgb(62, 68, 82),
            CardBorder: Color.FromArgb(52, 57, 70),
            PrimaryText: Color.FromArgb(243, 244, 246),
            SecondaryText: Color.FromArgb(180, 187, 200),
            AccentText: Color.FromArgb(96, 178, 255),
            AccentButtonBackground: Color.FromArgb(0, 120, 212),
            AccentHover: Color.FromArgb(28, 138, 224),
            SecondaryButtonBackground: Color.FromArgb(46, 51, 64),
            SecondaryButtonHover: Color.FromArgb(58, 65, 81));

        public static ThemePalette Light { get; } = new(
            WindowBackground: Color.FromArgb(245, 246, 249),
            HeaderBackground: Color.FromArgb(255, 255, 255),
            CardBackground: Color.FromArgb(255, 255, 255),
            ThumbnailBackground: Color.FromArgb(232, 235, 240),
            Border: Color.FromArgb(204, 210, 220),
            CardBorder: Color.FromArgb(222, 226, 234),
            PrimaryText: Color.FromArgb(24, 26, 32),
            SecondaryText: Color.FromArgb(92, 99, 112),
            AccentText: Color.FromArgb(0, 103, 192),
            AccentButtonBackground: Color.FromArgb(0, 103, 192),
            AccentHover: Color.FromArgb(16, 119, 209),
            SecondaryButtonBackground: Color.FromArgb(240, 242, 246),
            SecondaryButtonHover: Color.FromArgb(228, 232, 238));
    }
}
