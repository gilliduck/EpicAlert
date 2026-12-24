using System.Runtime.InteropServices;
using EpicAlert.App.Services;
using EpicAlert.Core.Services;

namespace EpicAlert.App;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\EpicAlert_SingleInstance";

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private const int AttachParentProcess = -1;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--check-once", StringComparison.OrdinalIgnoreCase)))
        {
            return RunCheckOnceCli();
        }

        if (args.Any(a => string.Equals(a, "--verify-toast", StringComparison.OrdinalIgnoreCase)))
        {
            return RunVerifyToastCli();
        }

        var stateStore = new StateStore();
        var logger = new FileLogger(stateStore.DataDirectory);
        var settings = stateStore.LoadSettings();
        var (_, locale) = EpicStoreClient.ResolveRegionAndLocale(settings);
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "epicalert.ico");

        using var httpClient = EpicStoreClient.CreateDefaultHttpClient();
        var imageCache = new ImageCacheService(stateStore.DataDirectory, httpClient, logger);
        using var toastNotifier = new ToastNotifier(imageCache, logger, locale);

        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // Still allow cold-start notification activation to be logged/handled if invoked while another instance exists.
            toastNotifier.Initialize(iconPath);
            logger.Info("Second instance detected; exiting.");
            return 0;
        }

        ApplicationConfiguration.Initialize();

        toastNotifier.Initialize(iconPath);
        var storeClient = new EpicStoreClient(httpClient);
        using var monitor = new BackgroundMonitorService(storeClient, stateStore, toastNotifier, imageCache, logger);

        logger.Info("EpicAlert started.");
        try
        {
            Application.Run(new TrayApplicationContext(monitor, toastNotifier, stateStore, logger, iconPath));
            logger.Info("EpicAlert exited cleanly.");
            return 0;
        }
        catch (Exception ex)
        {
            logger.Error("Fatal unhandled exception in EpicAlert.", ex);
            return 1;
        }
    }

    private static int RunCheckOnceCli()
    {
        AttachConsole(AttachParentProcess);

        var stateStore = new StateStore();
        var logger = new FileLogger(stateStore.DataDirectory);

        try
        {
            var settings = stateStore.LoadSettings();
            var (country, locale) = EpicStoreClient.ResolveRegionAndLocale(settings);
            var nowUtc = DateTimeOffset.UtcNow;

            using var httpClient = EpicStoreClient.CreateDefaultHttpClient();
            var client = new EpicStoreClient(httpClient);
            var snapshot = client.FetchFreeGamesAsync(country, locale).GetAwaiter().GetResult();
            var decision = AdaptiveScheduler.ComputeNextCheck(nowUtc, snapshot, 0, 0, settings);

            var lines = new List<string>
            {
                $"Region: {country} | Locale: {locale}",
                $"Fetched (UTC): {snapshot.FetchedAtUtc:O}",
                $"Active Free Offers ({snapshot.ActiveOffers.Count}):"
            };

            foreach (var offer in snapshot.ActiveOffers)
            {
                var mysteryTag = offer.IsMysteryPlaceholder ? " [MYSTERY]" : string.Empty;
                lines.Add($"  - {offer.Title}{mysteryTag} | {offer.OriginalPriceFormatted ?? "N/A"} -> FREE | {offer.StartDateUtc:u} to {offer.EndDateUtc:u} ({offer.Duration.TotalHours:0.#}h)");
                lines.Add($"    Launcher: {offer.LauncherUrl}");
                lines.Add($"    Web:      {offer.WebUrl}");
                lines.Add($"    Image:    {offer.ImageUrl ?? "(none)"}");
            }

            lines.Add($"Upcoming Free Offers ({snapshot.UpcomingOffers.Count}):");
            foreach (var offer in snapshot.UpcomingOffers)
            {
                var mysteryTag = offer.IsMysteryPlaceholder ? " [MYSTERY]" : string.Empty;
                lines.Add($"  - {offer.Title}{mysteryTag} | {offer.StartDateUtc:u} to {offer.EndDateUtc:u} ({offer.Duration.TotalHours:0.#}h)");
            }

            lines.Add($"Next Check: in {decision.Delay.TotalMinutes:0.0}m ({decision.NextCheckUtc:u}) | RapidMode={decision.IsRapidMode} | Reason={decision.Reason}");
            lines.Add($"Epic Launcher Registered: {StoreLauncher.IsEpicLauncherProtocolRegistered(out var reason)} {(reason is null ? string.Empty : $"({reason})")}");

            var report = string.Join(Environment.NewLine, lines);
            Console.WriteLine(report);
            logger.Info("Check-once result:" + Environment.NewLine + report);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            logger.Error("Check-once failed.", ex);
            return 1;
        }
    }

    private static int RunVerifyToastCli()
    {
        AttachConsole(AttachParentProcess);

        try
        {
            var stateStore = new StateStore();
            var logger = new FileLogger(stateStore.DataDirectory);
            var settings = stateStore.LoadSettings();
            var (_, locale) = EpicStoreClient.ResolveRegionAndLocale(settings);
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "epicalert.ico");

            using var httpClient = EpicStoreClient.CreateDefaultHttpClient();
            var imageCache = new ImageCacheService(stateStore.DataDirectory, httpClient, logger);
            using var toastNotifier = new ToastNotifier(imageCache, logger, locale);

            var ok = toastNotifier.Initialize(iconPath);
            Console.WriteLine($"AppNotificationManager.Register OK: {ok}");
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"VERIFY ERROR: {ex}");
            return 1;
        }
    }
}
