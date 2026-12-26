using EpicAlert.App.UI;
using EpicAlert.Core.Models;
using EpicAlert.Core.Services;

namespace EpicAlert.App.Services;

public sealed class PersistentAlertService : IDisposable
{
    private const string TestAlertKey = "__test_alert__";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(15);

    private readonly StateStore _stateStore;
    private readonly FileLogger _logger;
    private readonly Func<string> _localeProvider;
    private readonly string _iconPath;
    private readonly AlertPresentationGuard _guard;
    private readonly Control _uiInvoker;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly System.Windows.Forms.Timer _unlockDelayTimer;

    private PersistentAlertForm? _form;
    private PendingAlert? _testAlert;
    private int _pendingCount;
    private string? _lastDeferReason;
    private bool _started;
    private bool _disposed;

    public event Action<int>? PendingCountChanged;

    public int PendingCount => _pendingCount;

    public PersistentAlertService(
        StateStore stateStore,
        FileLogger logger,
        Func<string> localeProvider,
        string iconPath)
    {
        _stateStore = stateStore;
        _logger = logger;
        _localeProvider = localeProvider;
        _iconPath = iconPath;

        _uiInvoker = new Control();
        _ = _uiInvoker.Handle;

        _guard = new AlertPresentationGuard(logger);
        _guard.DesktopAvailable += OnDesktopAvailable;
        _guard.DisplayOrSessionChanged += OnDisplayOrSessionChanged;

        _refreshTimer = new System.Windows.Forms.Timer
        {
            Interval = (int)RefreshInterval.TotalMilliseconds
        };
        _refreshTimer.Tick += (_, _) => EvaluateAlerts(forceShow: false);

        _unlockDelayTimer = new System.Windows.Forms.Timer
        {
            Interval = 1500
        };
        _unlockDelayTimer.Tick += (_, _) =>
        {
            _unlockDelayTimer.Stop();
            EvaluateAlerts(forceShow: false);
        };
    }

    public void Start()
    {
        RunOnUiThread(() =>
        {
            if (_disposed || _started)
            {
                return;
            }

            _started = true;
            _logger.Info("PersistentAlertService started.");
            EvaluateAlerts(forceShow: false);
        });
    }

    public void NotifyStateChanged(bool forceShow = false)
    {
        RunOnUiThread(() => EvaluateAlerts(forceShow));
    }

    public void ShowPendingAlertsNow()
    {
        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            var nowUtc = DateTimeOffset.UtcNow;
            _stateStore.UpdateState(state =>
            {
                StateStore.PruneExpiredPendingAlerts(state, nowUtc);
                foreach (var alert in state.PendingAlerts)
                {
                    alert.SnoozedUntilUtc = null;
                }
            });

            if (_testAlert is not null)
            {
                _testAlert.SnoozedUntilUtc = null;
            }

            EvaluateAlerts(forceShow: true);
        });
    }

    public void ShowTestAlert(string locale)
    {
        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            var nowUtc = DateTimeOffset.UtcNow;
            _testAlert = new PendingAlert
            {
                NotificationKey = TestAlertKey,
                OfferId = TestAlertKey,
                Title = "EpicAlert Test Alert",
                Description = "Persistent alerts stay on screen until you Claim, Snooze, or Dismiss them.",
                WebUrl = $"https://store.epicgames.com/{locale}/free-games",
                LauncherUrl = "com.epicgames.launcher://store/free-games",
                ImageUrl = null,
                LocalImagePath = null,
                OriginalPriceFormatted = "$29.99",
                StartDateUtc = nowUtc,
                EndDateUtc = nowUtc.AddHours(24),
                FirstAlertedUtc = nowUtc,
                SnoozedUntilUtc = null
            };

            _logger.Info("Showing ephemeral persistent test alert.");
            EvaluateAlerts(forceShow: true);
        });
    }

    private void EvaluateAlerts(bool forceShow)
    {
        if (_disposed)
        {
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var settings = _stateStore.LoadSettings();

        var stateSnapshot = _stateStore.UpdateState(state =>
        {
            var removed = StateStore.PruneExpiredPendingAlerts(state, nowUtc);
            if (removed > 0)
            {
                _logger.Info($"Pruned {removed} expired pending alert(s).");
            }

            return new
            {
                TotalPending = state.PendingAlerts.Count,
                DueAlerts = StateStore.GetDuePendingAlerts(state, nowUtc)
            };
        });

        UpdatePendingCount(stateSnapshot.TotalPending);

        if (_testAlert is not null && _testAlert.EndDateUtc <= nowUtc)
        {
            _testAlert = null;
        }

        var alertsToShow = new List<PendingAlert>(stateSnapshot.DueAlerts);
        if (_testAlert is not null && (!_testAlert.SnoozedUntilUtc.HasValue || _testAlert.SnoozedUntilUtc.Value <= nowUtc || forceShow))
        {
            alertsToShow.Add(_testAlert);
        }

        var hasAnyAlerts = stateSnapshot.TotalPending > 0 || _testAlert is not null;
        if (hasAnyAlerts && !_refreshTimer.Enabled)
        {
            _refreshTimer.Start();
        }
        else if (!hasAnyAlerts && _refreshTimer.Enabled)
        {
            _refreshTimer.Stop();
        }

        if (alertsToShow.Count == 0)
        {
            _lastDeferReason = null;
            if (_form is not null && _form.Visible)
            {
                _form.Hide();
            }

            return;
        }

        if (!forceShow && !_guard.CanShowPopup(settings.DeferDuringFullscreen, out var reason))
        {
            if (!string.Equals(_lastDeferReason, reason, StringComparison.Ordinal))
            {
                _logger.Info($"Deferring {alertsToShow.Count} alert(s) ({reason}).");
                _lastDeferReason = reason;
            }

            return;
        }

        _lastDeferReason = null;
        var form = EnsureForm();
        form.SetAlerts(alertsToShow);
        form.ShowWithoutStealingFocus();
    }

    private PersistentAlertForm EnsureForm()
    {
        if (_form is null || _form.IsDisposed)
        {
            _form = new PersistentAlertForm(_iconPath);
            _form.ClaimRequested += OnClaimRequested;
            _form.SnoozeRequested += OnSnoozeRequested;
            _form.DismissRequested += OnDismissRequested;
            _form.SnoozeAllRequested += OnSnoozeAllRequested;
            _form.DismissAllRequested += OnDismissAllRequested;
            _form.OpenAllFreeGamesRequested += OnOpenAllFreeGamesRequested;
        }

        return _form;
    }

    private void OnClaimRequested(PendingAlert alert)
    {
        StoreLauncher.OpenOffer(alert.LauncherUrl, alert.WebUrl, _logger);

        if (string.Equals(alert.NotificationKey, TestAlertKey, StringComparison.Ordinal))
        {
            _testAlert = null;
            _logger.Info("Test alert claimed and cleared.");
            EvaluateAlerts(forceShow: false);
            return;
        }

        var settings = _stateStore.LoadSettings();
        if (settings.DismissOnClaim)
        {
            var nowUtc = DateTimeOffset.UtcNow;
            _stateStore.UpdateState(state => StateStore.AcknowledgeAlert(state, alert.NotificationKey, nowUtc));
            _logger.Info($"Claimed and auto-dismissed alert for '{alert.Title}' ({alert.NotificationKey}).");
            EvaluateAlerts(forceShow: false);
        }
        else
        {
            _logger.Info($"Claim clicked for '{alert.Title}' (kept visible per DismissOnClaim=false).");
        }
    }

    private void OnDismissRequested(PendingAlert alert)
    {
        if (string.Equals(alert.NotificationKey, TestAlertKey, StringComparison.Ordinal))
        {
            _testAlert = null;
            _logger.Info("Test alert dismissed.");
            EvaluateAlerts(forceShow: false);
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        _stateStore.UpdateState(state => StateStore.AcknowledgeAlert(state, alert.NotificationKey, nowUtc));
        _logger.Info($"Dismissed alert for '{alert.Title}' ({alert.NotificationKey}).");
        EvaluateAlerts(forceShow: false);
    }

    private void OnSnoozeRequested(PendingAlert alert, TimeSpan duration)
    {
        var untilUtc = DateTimeOffset.UtcNow + duration;

        if (string.Equals(alert.NotificationKey, TestAlertKey, StringComparison.Ordinal))
        {
            if (_testAlert is not null)
            {
                _testAlert.SnoozedUntilUtc = untilUtc;
            }

            _logger.Info($"Snoozed test alert for {duration.TotalHours:0.#}h.");
            EvaluateAlerts(forceShow: false);
            return;
        }

        _stateStore.UpdateState(state => StateStore.SnoozeAlert(state, alert.NotificationKey, untilUtc));
        _logger.Info($"Snoozed alert '{alert.Title}' until {untilUtc.ToLocalTime():MMM d, HH:mm}.");
        EvaluateAlerts(forceShow: false);
    }

    private void OnSnoozeAllRequested(TimeSpan duration)
    {
        var untilUtc = DateTimeOffset.UtcNow + duration;

        if (_testAlert is not null)
        {
            _testAlert.SnoozedUntilUtc = untilUtc;
        }

        var count = _stateStore.UpdateState(state => StateStore.SnoozeAllAlerts(state, untilUtc));
        _logger.Info($"Snoozed {count} pending alert(s) until {untilUtc.ToLocalTime():MMM d, HH:mm}.");
        EvaluateAlerts(forceShow: false);
    }

    private void OnDismissAllRequested()
    {
        _testAlert = null;
        var nowUtc = DateTimeOffset.UtcNow;
        var count = _stateStore.UpdateState(state => StateStore.AcknowledgeAllAlerts(state, nowUtc));
        _logger.Info($"Dismissed all ({count}) pending alert(s).");
        EvaluateAlerts(forceShow: false);
    }

    private void OnOpenAllFreeGamesRequested()
    {
        var locale = _localeProvider();
        var webUrl = $"https://store.epicgames.com/{locale}/free-games";
        const string launcherUrl = "com.epicgames.launcher://store/free-games";
        StoreLauncher.OpenOffer(launcherUrl, webUrl, _logger);
    }

    private void OnDesktopAvailable()
    {
        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            _unlockDelayTimer.Stop();
            _unlockDelayTimer.Start();
        });
    }

    private void OnDisplayOrSessionChanged()
    {
        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (_form is not null && !_form.IsDisposed && _form.Visible)
            {
                _form.ShowWithoutStealingFocus();
            }
            else
            {
                EvaluateAlerts(forceShow: false);
            }
        });
    }

    private void UpdatePendingCount(int newCount)
    {
        if (_pendingCount == newCount)
        {
            return;
        }

        _pendingCount = newCount;
        PendingCountChanged?.Invoke(newCount);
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _guard.DesktopAvailable -= OnDesktopAvailable;
        _guard.DisplayOrSessionChanged -= OnDisplayOrSessionChanged;
        _guard.Dispose();

        _refreshTimer.Stop();
        _refreshTimer.Dispose();
        _unlockDelayTimer.Stop();
        _unlockDelayTimer.Dispose();

        if (_form is not null && !_form.IsDisposed)
        {
            _form.ClaimRequested -= OnClaimRequested;
            _form.SnoozeRequested -= OnSnoozeRequested;
            _form.DismissRequested -= OnDismissRequested;
            _form.SnoozeAllRequested -= OnSnoozeAllRequested;
            _form.DismissAllRequested -= OnDismissAllRequested;
            _form.OpenAllFreeGamesRequested -= OnOpenAllFreeGamesRequested;
            _form.Dispose();
        }

        _uiInvoker.Dispose();
    }
}
