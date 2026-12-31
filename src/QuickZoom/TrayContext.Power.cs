using System;
using Microsoft.Win32;

namespace QuickZoom;

internal sealed partial class TrayContext
{
    private void SubscribePowerAndSessionChanges()
    {
        try
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
        }
        catch (Exception ex)
        {
            ErrorLog.WriteAlways("Power.Subscribe", ex.ToString());
        }
    }

    private void UnsubscribePowerAndSessionChanges()
    {
        try
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
        }
        catch (Exception ex)
        {
            ErrorLog.WriteAlways("Power.Unsubscribe", ex.ToString());
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            RunOnUiThread("Power.ClearInput", ClearHeldInput);
            ErrorLog.WriteAlways("Power.Suspend", "System suspend notification received.");
            return;
        }

        if (e.Mode == PowerModes.Resume)
        {
            ErrorLog.WriteAlways("Power.Resume", "System resume notification received.");
            RecoverAfterResume("Power.Resume");
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or
            SessionSwitchReason.RemoteDisconnect)
            RunOnUiThread("Session.ClearInput", ClearHeldInput);
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon or
            SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            ErrorLog.WriteAlways("Session." + e.Reason, "Session switch notification received.");
            RecoverAfterResume("Session." + e.Reason);
        }
    }

    private void ClearHeldInput()
    {
        ResetTrackedModifierKeys();
        ResetEnableKeySuppressionState();
        _expiredActivationUps.Clear();
        _activationTimer?.Stop();
        _invertKeyPressed = false;
        _followCursorKeyPressed = false;
        _zoomModeCycleKeyPressed = false;
        _leftMouseButtonPressed = false;
        _rightMouseButtonPressed = false;
        _zoomModeMouseChordTriggered = false;
        _suppressLeftMouseButtonUp = false;
        _suppressRightMouseButtonUp = false;
        _suppressedShortcutKeyUps.Clear();
        _wheelDeltaRemainder = 0;
    }

    private void RecoverAfterResume(string source)
    {
        RunOnUiThread(source, () =>
        {
            ResetActivityTracking();
            ClearHeldInput();
            _animAnchorValid = false;
            _animTimer?.Stop();
            _monitorLayoutDirty = true;
            InvalidateMonitorCaches(topologyChanged: true);

            EnsureSelectedMonitorsValid();
            EnsureLockedScreenStillValid();

            if (!_startupInitialized)
            {
                if (IsShellReady())
                {
                    CompleteStartupInitialization();
                }
            }
            else
            {
                ScheduleTrayIconRecovery();
            }

            if (_magActive || _zoomPercent > 100 || _invertColors)
            {
                ApplyTransformCurrentPoint();
            }

            ErrorLog.WriteAlways(source, "Resume recovery completed.");
        });
    }
}
