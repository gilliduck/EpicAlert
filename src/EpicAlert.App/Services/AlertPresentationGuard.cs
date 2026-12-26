using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace EpicAlert.App.Services;

public sealed class AlertPresentationGuard : IDisposable
{
    private enum QueryUserNotificationState
    {
        NotUserInteractive = 1,
        Busy = 2,
        RunningD3DFullScreen = 3,
        PresentationMode = 4,
        AcceptsNotifications = 5,
        QuietTime = 6,
        App = 7
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out QueryUserNotificationState pquns);

    private readonly FileLogger _logger;
    private volatile bool _isSessionLocked;
    private bool _disposed;

    public event Action? DesktopAvailable;
    public event Action? DisplayOrSessionChanged;

    public AlertPresentationGuard(FileLogger logger)
    {
        _logger = logger;

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public bool CanShowPopup(bool deferDuringFullscreen, out string reason)
    {
        if (_isSessionLocked)
        {
            reason = "session locked";
            return false;
        }

        try
        {
            var hr = SHQueryUserNotificationState(out var state);
            if (hr == 0)
            {
                if (state == QueryUserNotificationState.NotUserInteractive)
                {
                    reason = "not user interactive";
                    return false;
                }

                if (deferDuringFullscreen &&
                    state is QueryUserNotificationState.Busy
                        or QueryUserNotificationState.RunningD3DFullScreen
                        or QueryUserNotificationState.PresentationMode
                        or QueryUserNotificationState.App)
                {
                    reason = state.ToString();
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"SHQueryUserNotificationState check failed: {ex.Message}");
        }

        reason = "ok";
        return true;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _isSessionLocked = true;
            _logger.Info("Session locked; deferring alert popups.");
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _isSessionLocked = false;
            _logger.Info("Session unlocked; scheduling alert check.");
            DesktopAvailable?.Invoke();
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            DisplayOrSessionChanged?.Invoke();
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        DisplayOrSessionChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }
}
