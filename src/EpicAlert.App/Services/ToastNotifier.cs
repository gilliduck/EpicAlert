using EpicAlert.Core.Models;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace EpicAlert.App.Services;

public sealed class ToastNotifier : IDisposable
{
    private readonly ImageCacheService _imageCache;
    private readonly FileLogger _logger;
    private readonly string _defaultLocale;
    private bool _isRegistered;
    private bool _disposed;

    public ToastNotifier(ImageCacheService imageCache, FileLogger logger, string defaultLocale)
    {
        _imageCache = imageCache;
        _logger = logger;
        _defaultLocale = defaultLocale;
    }

    public bool Initialize(string iconPath)
    {
        try
        {
            // Hook NotificationInvoked BEFORE Register so clicks route to this process.
            AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;

            var fullIconPath = Path.GetFullPath(iconPath);
            if (File.Exists(fullIconPath))
            {
                AppNotificationManager.Default.Register("EpicAlert", new Uri(fullIconPath));
            }
            else
            {
                AppNotificationManager.Default.Register();
            }

            _isRegistered = true;
            _logger.Info($"AppNotificationManager registered (icon exists: {File.Exists(fullIconPath)}).");

            HandleColdStartActivation();
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to initialize Windows App SDK AppNotificationManager.", ex);
            return false;
        }
    }

    public async Task ShowFreeGameToastAsync(FreeGameOffer offer, string locale, CancellationToken cancellationToken)
    {
        if (!_isRegistered)
        {
            _logger.Warn($"Skipped toast for '{offer.Title}' because AppNotificationManager is not registered.");
            return;
        }

        var localEnd = offer.EndDateUtc.ToLocalTime();
        var priceLine = string.IsNullOrWhiteSpace(offer.OriginalPriceFormatted)
            ? $"Free until {localEnd:ddd, MMM d, h:mm tt}"
            : $"{offer.OriginalPriceFormatted} -> Free until {localEnd:ddd, MMM d, h:mm tt}";

        var builder = new AppNotificationBuilder()
            .AddArgument("action", "open_offer")
            .AddArgument("launcherUrl", offer.LauncherUrl)
            .AddArgument("webUrl", offer.WebUrl)
            .AddText($"Free on Epic Games: {offer.Title}")
            .AddText(priceLine);

        if (!string.IsNullOrWhiteSpace(offer.Description))
        {
            builder.AddText(Truncate(offer.Description, 140));
        }

        var localImagePath = await _imageCache.GetOrDownloadImageAsync(offer.ImageUrl, offer.Id, cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(localImagePath) && File.Exists(localImagePath))
        {
            builder.SetHeroImage(new Uri(localImagePath));
        }

        var freeGamesWebUrl = $"https://store.epicgames.com/{locale}/free-games";
        const string freeGamesLauncherUrl = "com.epicgames.launcher://store/free-games";

        builder
            .AddButton(new AppNotificationButton("Claim Free Game")
                .AddArgument("action", "open_offer")
                .AddArgument("launcherUrl", offer.LauncherUrl)
                .AddArgument("webUrl", offer.WebUrl))
            .AddButton(new AppNotificationButton("All Free Games")
                .AddArgument("action", "open_offer")
                .AddArgument("launcherUrl", freeGamesLauncherUrl)
                .AddArgument("webUrl", freeGamesWebUrl));

        var notification = builder.BuildNotification();
        AppNotificationManager.Default.Show(notification);
        _logger.Info($"Toast sent for '{offer.Title}' ({offer.NotificationKey}).");
    }

    public void ShowTestToast(string locale)
    {
        if (!_isRegistered)
        {
            _logger.Warn("Cannot send test toast: AppNotificationManager is not registered.");
            return;
        }

        var webUrl = $"https://store.epicgames.com/{locale}/free-games";
        const string launcherUrl = "com.epicgames.launcher://store/free-games";

        var notification = new AppNotificationBuilder()
            .AddArgument("action", "open_offer")
            .AddArgument("launcherUrl", launcherUrl)
            .AddArgument("webUrl", webUrl)
            .AddText("EpicAlert Test Notification")
            .AddText("Windows 11 notifications are working. Click to open Epic Free Games.")
            .AddButton(new AppNotificationButton("Open Free Games")
                .AddArgument("action", "open_offer")
                .AddArgument("launcherUrl", launcherUrl)
                .AddArgument("webUrl", webUrl))
            .BuildNotification();

        AppNotificationManager.Default.Show(notification);
        _logger.Info("Test toast sent.");
    }

    private void HandleColdStartActivation()
    {
        try
        {
            var activatedArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
            if (activatedArgs.Kind == ExtendedActivationKind.AppNotification &&
                activatedArgs.Data is AppNotificationActivatedEventArgs notificationArgs)
            {
                _logger.Info($"Handling cold-start notification activation: {notificationArgs.Argument}");
                DispatchArguments(notificationArgs.Arguments);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Unable to inspect cold-start activation args: {ex.Message}");
        }
    }

    private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        _logger.Info($"Notification invoked: {args.Argument}");
        DispatchArguments(args.Arguments);
    }

    private void DispatchArguments(IDictionary<string, string> arguments)
    {
        if (!arguments.TryGetValue("action", out var action))
        {
            return;
        }

        var fallbackWebUrl = $"https://store.epicgames.com/{_defaultLocale}/free-games";
        const string fallbackLauncherUrl = "com.epicgames.launcher://store/free-games";

        if (string.Equals(action, "open_offer", StringComparison.OrdinalIgnoreCase))
        {
            var launcherUrl = arguments.TryGetValue("launcherUrl", out var l) ? l : fallbackLauncherUrl;
            var webUrl = arguments.TryGetValue("webUrl", out var w) ? w : fallbackWebUrl;
            StoreLauncher.OpenOffer(launcherUrl, webUrl, _logger);
        }
        else if (string.Equals(action, "open_free_games", StringComparison.OrdinalIgnoreCase))
        {
            var locale = arguments.TryGetValue("locale", out var loc) && !string.IsNullOrWhiteSpace(loc)
                ? loc
                : _defaultLocale;
            StoreLauncher.OpenOffer(fallbackLauncherUrl, $"https://store.epicgames.com/{locale}/free-games", _logger);
        }
    }

    private static string Truncate(string text, int maxLength)
    {
        var singleLine = text.ReplaceLineEndings(" ").Trim();
        return singleLine.Length <= maxLength ? singleLine : singleLine[..(maxLength - 3)].TrimEnd() + "...";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_isRegistered)
        {
            try
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                AppNotificationManager.Default.Unregister();
                _logger.Info("AppNotificationManager unregistered.");
            }
            catch (Exception ex)
            {
                _logger.Warn($"Failed to unregister AppNotificationManager: {ex.Message}");
            }
        }
    }
}
