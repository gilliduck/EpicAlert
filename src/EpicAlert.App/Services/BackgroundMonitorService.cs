using System.Net.NetworkInformation;
using EpicAlert.Core.Models;
using EpicAlert.Core.Services;
using Microsoft.Win32;

namespace EpicAlert.App.Services;

public sealed class MonitorStatus
{
    public EpicCatalogSnapshot? LastSnapshot { get; init; }
    public ScheduleDecision? LastDecision { get; init; }
    public DateTimeOffset? LastCheckUtc { get; init; }
    public string? LastError { get; init; }
    public bool IsChecking { get; init; }
    public string Country { get; init; } = "US";
    public string Locale { get; init; } = "en-US";
}

public sealed class BackgroundMonitorService : IDisposable
{
    private readonly IEpicStoreClient _storeClient;
    private readonly StateStore _stateStore;
    private readonly PersistentAlertService _alertService;
    private readonly ImageCacheService _imageCache;
    private readonly FileLogger _logger;

    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly CancellationTokenSource _shutdownCts = new();
    private CancellationTokenSource _delayCts = new();
    private readonly object _delaySync = new();

    private Task? _loopTask;
    private AppSettings _settings;
    private EpicCatalogSnapshot? _lastSnapshot;
    private ScheduleDecision? _lastDecision;
    private DateTimeOffset? _lastCheckUtc;
    private string? _lastError;
    private bool _isChecking;
    private int _consecutiveFailures;
    private int _rolloverRetryCount;
    private DateTimeOffset? _lastExpectedTransitionUtc;
    private string _country;
    private string _locale;
    private bool _disposed;

    public event Action<MonitorStatus>? StatusUpdated;

    public string Country => _country;
    public string Locale => _locale;

    public BackgroundMonitorService(
        IEpicStoreClient storeClient,
        StateStore stateStore,
        PersistentAlertService alertService,
        ImageCacheService imageCache,
        FileLogger logger)
    {
        _storeClient = storeClient;
        _stateStore = stateStore;
        _alertService = alertService;
        _imageCache = imageCache;
        _logger = logger;

        _settings = _stateStore.LoadSettings();
        (_country, _locale) = EpicStoreClient.ResolveRegionAndLocale(_settings);
    }

    public MonitorStatus GetStatus() => new()
    {
        LastSnapshot = _lastSnapshot,
        LastDecision = _lastDecision,
        LastCheckUtc = _lastCheckUtc,
        LastError = _lastError,
        IsChecking = _isChecking,
        Country = _country,
        Locale = _locale
    };

    public void Start()
    {
        if (_loopTask is not null)
        {
            return;
        }

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

        _logger.Info($"Starting background monitor (region={_country}, locale={_locale}, normal={_settings.NormalPollMinutes}m, rapid={_settings.RapidPollMinutes}m).");
        _loopTask = Task.Run(() => RunLoopAsync(_shutdownCts.Token));
    }

    public void RequestImmediateCheck(string reason = "manual check")
    {
        _logger.Info($"Scheduling immediate check ({reason}).");
        WakeLoop();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await CheckOnceAsync(ct).ConfigureAwait(false);

            var delay = _lastDecision?.Delay ?? TimeSpan.FromMinutes(Math.Max(5, _settings.NormalPollMinutes));
            if (delay < TimeSpan.FromSeconds(15))
            {
                delay = TimeSpan.FromSeconds(15);
            }

            CancellationTokenSource linkedCts;
            lock (_delaySync)
            {
                _delayCts.Dispose();
                _delayCts = new CancellationTokenSource();
                linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _delayCts.Token);
            }

            using (linkedCts)
            {
                try
                {
                    await Task.Delay(delay, linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Woken early for manual check, resume, or reconnect.
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public async Task CheckOnceAsync(CancellationToken ct)
    {
        if (!await _checkGate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            _isChecking = true;
            NotifyStatusChanged();

            _settings = _stateStore.LoadSettings();
            (_country, _locale) = EpicStoreClient.ResolveRegionAndLocale(_settings);

            var nowUtc = DateTimeOffset.UtcNow;
            var snapshot = await _storeClient.FetchFreeGamesAsync(_country, _locale, ct).ConfigureAwait(false);

            var previousKeys = _lastSnapshot?.ActiveOffers
                .Where(o => !o.IsMysteryPlaceholder)
                .Select(o => o.NotificationKey)
                .ToHashSet(StringComparer.Ordinal) ?? [];

            var currentState = _stateStore.LoadState();
            var isFirstRunPreview = currentState.LastSuccessfulCheckUtc is null;
            var activeNonMystery = snapshot.ActiveOffers.Where(o => !o.IsMysteryPlaceholder).ToList();
            var imagePaths = new Dictionary<string, string?>(StringComparer.Ordinal);

            if (!(isFirstRunPreview && !_settings.NotifyOnFirstRun))
            {
                foreach (var offer in activeNonMystery)
                {
                    if (currentState.NotifiedOffers.ContainsKey(offer.NotificationKey))
                    {
                        continue;
                    }

                    var existingPending = currentState.PendingAlerts.FirstOrDefault(p =>
                        string.Equals(p.NotificationKey, offer.NotificationKey, StringComparison.Ordinal));
                    if (existingPending is not null &&
                        !string.IsNullOrWhiteSpace(existingPending.LocalImagePath) &&
                        File.Exists(existingPending.LocalImagePath))
                    {
                        imagePaths[offer.NotificationKey] = existingPending.LocalImagePath;
                        continue;
                    }

                    var localImagePath = await _imageCache.GetOrDownloadImageAsync(offer.ImageUrl, offer.Id, ct)
                        .ConfigureAwait(false);
                    imagePaths[offer.NotificationKey] = localImagePath;
                }
            }

            var addedCount = 0;
            var seededCount = 0;
            var wasFirstRunSilentSeed = false;
            var prunedPending = 0;

            _stateStore.UpdateState(state =>
            {
                prunedPending = StateStore.PruneExpiredPendingAlerts(state, nowUtc);
                var isFirstRun = state.LastSuccessfulCheckUtc is null;
                var newActiveOffers = StateStore.GetUnnotifiedActiveOffers(snapshot, state);

                if (isFirstRun && !_settings.NotifyOnFirstRun)
                {
                    wasFirstRunSilentSeed = true;
                    seededCount = newActiveOffers.Count;
                    StateStore.MarkNotified(state, newActiveOffers, nowUtc);
                }
                else
                {
                    addedCount = StateStore.UpsertPendingAlerts(state, activeNonMystery, imagePaths, nowUtc);
                }

                state.LastSuccessfulCheckUtc = nowUtc;
            });

            if (wasFirstRunSilentSeed)
            {
                _logger.Info($"First run silent seed: recorded {seededCount} active offer(s).");
            }
            else if (addedCount > 0 || prunedPending > 0)
            {
                _logger.Info($"Alert queue updated: +{addedCount} new pending, -{prunedPending} expired.");
            }

            _alertService.NotifyStateChanged();

            var currentNonMysteryKeys = snapshot.ActiveOffers
                .Where(o => !o.IsMysteryPlaceholder)
                .Select(o => o.NotificationKey)
                .ToHashSet(StringComparer.Ordinal);

            var sawNewReveal = currentNonMysteryKeys.Any(k => !previousKeys.Contains(k));
            var crossedExpectedTransition = _lastExpectedTransitionUtc.HasValue && nowUtc >= _lastExpectedTransitionUtc.Value;
            var hasActiveMystery = snapshot.ActiveOffers.Any(o => o.IsMysteryPlaceholder);

            if (sawNewReveal && !hasActiveMystery)
            {
                _rolloverRetryCount = 0;
            }
            else if (hasActiveMystery || (crossedExpectedTransition && !sawNewReveal))
            {
                _rolloverRetryCount = Math.Min(_rolloverRetryCount + 1, 3);
            }
            else
            {
                _rolloverRetryCount = 0;
            }

            _consecutiveFailures = 0;
            _lastError = null;
            _lastSnapshot = snapshot;
            _lastCheckUtc = nowUtc;
            _lastExpectedTransitionUtc = AdaptiveScheduler.FindEarliestFutureTransition(nowUtc, snapshot);
            _lastDecision = AdaptiveScheduler.ComputeNextCheck(nowUtc, snapshot, _consecutiveFailures, _rolloverRetryCount, _settings);

            _imageCache.PruneOldImages();

            _logger.Info(
                $"Check succeeded: {snapshot.ActiveOffers.Count} active ({snapshot.ActiveOffers.Count(o => o.IsMysteryPlaceholder)} mystery), " +
                $"{snapshot.UpcomingOffers.Count} upcoming. Next check in {_lastDecision.Delay.TotalMinutes:0.0}m ({_lastDecision.Reason}).");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            _consecutiveFailures++;
            _lastError = ex.Message;
            _lastCheckUtc = DateTimeOffset.UtcNow;
            _lastDecision = AdaptiveScheduler.ComputeNextCheck(_lastCheckUtc.Value, _lastSnapshot, _consecutiveFailures, _rolloverRetryCount, _settings);
            _logger.Error($"Check failed (#{_consecutiveFailures}); retrying in {_lastDecision.Delay.TotalMinutes:0.0}m.", ex);
        }
        finally
        {
            _isChecking = false;
            _checkGate.Release();
            NotifyStatusChanged();
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            ScheduleDebouncedWake("system resume");
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable)
        {
            ScheduleDebouncedWake("network available");
        }
    }

    private void ScheduleDebouncedWake(string reason)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), _shutdownCts.Token).ConfigureAwait(false);
                RequestImmediateCheck(reason);
            }
            catch (OperationCanceledException)
            {
                // Shutting down.
            }
        });
    }

    private void WakeLoop()
    {
        lock (_delaySync)
        {
            try
            {
                if (!_delayCts.IsCancellationRequested)
                {
                    _delayCts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
                // Loop transitioning to next delay.
            }
        }
    }

    private void NotifyStatusChanged()
    {
        StatusUpdated?.Invoke(GetStatus());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;

        _shutdownCts.Cancel();
        WakeLoop();

        try
        {
            _loopTask?.Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Ignore shutdown cancellation/timeout exceptions.
        }

        lock (_delaySync)
        {
            _delayCts.Dispose();
        }

        _shutdownCts.Dispose();
        _checkGate.Dispose();
    }
}
