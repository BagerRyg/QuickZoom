using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace QuickZoom;

internal sealed partial class TrayContext
{
    private enum DisplaySelectionMode
    {
        AllDisplays = 0,
        MonitorUnderCursor = 1,
        CustomSelection = 2
    }

    private void SubscribeDisplayChanges()
    {
        try
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }
        catch
        {
            // Best effort.
        }
    }

    private void UnsubscribeDisplayChanges()
    {
        try
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        }
        catch
        {
            // Best effort.
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        RunOnUiThread("DisplaySettingsChanged", () =>
        {
            InvalidateMonitorCaches(topologyChanged: true);
            EnsureSelectedMonitorsValid();
            EnsureLockedScreenStillValid();
            _monitorLayoutDirty = true;
            PopulateDisplayOptionsHost();
            UpdateTrayPopupState();
            RefreshDisplaySettingsUi();

            if (_magActive)
            {
                ApplyTransformCurrentPoint();
            }
        });
    }

    private void EnsureSelectedMonitorsValid()
    {
        var availableNames = new HashSet<string>(
            Screen.AllScreens.Select(s => s.DeviceName),
            StringComparer.OrdinalIgnoreCase);

        _selectedMonitorDeviceNames.RemoveWhere(name => !availableNames.Contains(name));

        if (_selectedMonitorDeviceNames.Count == 0)
        {
            foreach (Screen screen in Screen.AllScreens)
            {
                _selectedMonitorDeviceNames.Add(screen.DeviceName);
            }
        }

        _cachedSelectedScreens = null;
    }

    private void InvalidateMonitorCaches(bool topologyChanged = false)
    {
        _cachedSelectedScreens = null;
        _dynamicSelectedScreens.Clear();
        if (topologyChanged)
        {
            ResetActivityTracking();
            _cachedOrderedScreens = null;
        }
    }

    private void EnsureLockedScreenStillValid()
    {
        if (_lockedScreen == null)
        {
            return;
        }

        _lockedScreen = Screen.AllScreens.FirstOrDefault(screen =>
            string.Equals(screen.DeviceName, _lockedScreen.DeviceName, StringComparison.OrdinalIgnoreCase));
    }

    private void PopulateDisplayOptionsHost()
    {
        if (_displayOptionsHost == null)
        {
            return;
        }

        _trayPopup?.PrepareContentUpdate(_displayOptionsHost);

        ThemePalette palette = CurrentTheme;
        EnsureSelectedMonitorsValid();
        _displayOptionsHost.SuspendLayout();
        for (int i = _displayOptionsHost.Controls.Count - 1; i >= 0; i--)
            _displayOptionsHost.Controls[i].Dispose();
        int rowWidth = Math.Max(
            ControlDrawing.ScaleLogical(_displayOptionsHost, 180),
            (_displayOptionsHost.Width > 0 ? _displayOptionsHost.Width : _displayOptionsHost.MinimumSize.Width) - _displayOptionsHost.Padding.Horizontal);

        var cursorRow = new TrayMenuRow(palette, L("Tray.MonitorUnderCursor"), UseCursorMonitorSelection ? L("Tray.DisplaySelected") : string.Empty)
        {
            Active = _displaySelectionMode == DisplaySelectionMode.MonitorUnderCursor,
            Compact = true,
            Width = rowWidth
        };
        cursorRow.ActionRequested += (_, _) =>
        {
            _displaySelectionMode = DisplaySelectionMode.MonitorUnderCursor;
            _lockedScreen = null;
            InvalidateMonitorCaches();
            _monitorLayoutDirty = true;
            SaveSettings();
            PopulateDisplayOptionsHost();
            UpdateTrayPopupState();
            RefreshDisplaySettingsUi();
            ApplyTransformCurrentPoint();
        };
        _displayOptionsHost.Controls.Add(cursorRow);

        List<Screen> screens = GetOrderedScreens();
        bool allDisplaysSelected = _displaySelectionMode == DisplaySelectionMode.AllDisplays;

        var allRow = new TrayMenuRow(palette, L("Tray.AllDisplays"), allDisplaysSelected ? L("Tray.DisplaySelected") : string.Empty)
        {
            Active = allDisplaysSelected,
            Compact = true,
            Width = rowWidth
        };
        allRow.ActionRequested += (_, _) =>
        {
            _displaySelectionMode = DisplaySelectionMode.AllDisplays;
            foreach (Screen screen in screens)
            {
                _selectedMonitorDeviceNames.Add(screen.DeviceName);
            }

            InvalidateMonitorCaches();
            _monitorLayoutDirty = true;
            SaveSettings();
            PopulateDisplayOptionsHost();
            UpdateTrayPopupState();
            RefreshDisplaySettingsUi();
            ApplyTransformCurrentPoint();
        };
        _displayOptionsHost.Controls.Add(allRow);

        int index = 1;
        foreach (Screen screen in screens)
        {
            string label = GetFriendlyScreenLabel(screen, index);

            bool selected = _displaySelectionMode == DisplaySelectionMode.AllDisplays ||
                            (_displaySelectionMode == DisplaySelectionMode.CustomSelection && _selectedMonitorDeviceNames.Contains(screen.DeviceName));
            var screenRow = new TrayMenuRow(palette, label, selected ? L("Tray.DisplayIncluded") : string.Empty)
            {
                Active = _displaySelectionMode == DisplaySelectionMode.CustomSelection && _selectedMonitorDeviceNames.Contains(screen.DeviceName),
                Compact = true,
                Width = rowWidth
            };
            string deviceName = screen.DeviceName;
            screenRow.ActionRequested += (_, _) => ToggleScreenSelection(deviceName);
            _displayOptionsHost.Controls.Add(screenRow);
            index++;
        }
        _displayOptionsHost.ResumeLayout(performLayout: true);
    }

    private void ToggleScreenSelection(string deviceName)
    {
        SetScreenSelection(deviceName, !_selectedMonitorDeviceNames.Contains(deviceName));
    }

    private void SetScreenSelection(string deviceName, bool included)
    {
        ResetExitConfirmation();
        _displaySelectionMode = DisplaySelectionMode.CustomSelection;
        if (included)
        {
            _selectedMonitorDeviceNames.Add(deviceName);
        }
        else
        {
            if (_selectedMonitorDeviceNames.Count == 1)
            {
                return;
            }

            _selectedMonitorDeviceNames.Remove(deviceName);
        }

        InvalidateMonitorCaches();
        _monitorLayoutDirty = true;
        SaveSettings();
        PopulateDisplayOptionsHost();
        UpdateTrayPopupState();
        RefreshDisplaySettingsUi();
        ApplyTransformCurrentPoint();
    }

    private DisplaySelectionMode GetDisplaySelectionMode()
    {
        return _displaySelectionMode;
    }

    private void SetDisplaySelectionMode(DisplaySelectionMode mode)
    {
        ResetExitConfirmation();

        switch (mode)
        {
            case DisplaySelectionMode.MonitorUnderCursor:
                _displaySelectionMode = DisplaySelectionMode.MonitorUnderCursor;
                _lockedScreen = null;
                break;

            case DisplaySelectionMode.AllDisplays:
                _displaySelectionMode = DisplaySelectionMode.AllDisplays;
                foreach (Screen screen in GetOrderedScreens())
                {
                    _selectedMonitorDeviceNames.Add(screen.DeviceName);
                }
                break;

            case DisplaySelectionMode.CustomSelection:
                _displaySelectionMode = DisplaySelectionMode.CustomSelection;
                EnsureSelectedMonitorsValid();
                if (_selectedMonitorDeviceNames.Count == 0)
                {
                    Screen primary = Screen.PrimaryScreen ?? GetOrderedScreens().First();
                    _selectedMonitorDeviceNames.Clear();
                    _selectedMonitorDeviceNames.Add(primary.DeviceName);
                }
                break;
        }

        InvalidateMonitorCaches();
        _monitorLayoutDirty = true;
        SaveSettings();
        RefreshMenuAndTrayUi(rebuildPopup: true);
        RefreshDisplaySettingsUi();
        ApplyTransformCurrentPoint();
    }

    private List<Screen> GetOrderedScreens()
    {
        return _cachedOrderedScreens ??= Screen.AllScreens
            .OrderByDescending(screen => screen.Primary)
            .ThenBy(screen => screen.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string GetFriendlyScreenLabel(Screen screen, int fallbackIndex)
    {
        int displayNumber = TryGetDisplayNumber(screen.DeviceName) ?? fallbackIndex;
        return displayNumber switch
        {
            1 => L("Tray.PrimaryDisplay"),
            2 => L("Tray.SecondaryDisplay"),
            _ => L("Tray.MonitorNumber", displayNumber)
        };
    }

    private static int? TryGetDisplayNumber(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return null;
        }

        const string marker = "DISPLAY";
        int markerIndex = deviceName.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return null;
        }

        string numericPart = deviceName[(markerIndex + marker.Length)..];
        return int.TryParse(numericPart, out int value) ? value : null;
    }

    private List<Screen> GetSelectedScreens()
    {
        if (_displaySelectionMode == DisplaySelectionMode.MonitorUnderCursor)
        {
            Screen selectedScreen;
            if (!_autoSwitchMonitor && _lockedScreen != null)
            {
                selectedScreen = _lockedScreen;
            }
            else if (GetCursorPos(out var pt))
            {
                Point point = _tracking.KeyboardActive && _lastTrackingPoint.HasValue
                    ? _lastTrackingPoint.Value : new Point(pt.X, pt.Y);
                selectedScreen = Screen.FromPoint(point);
                if (!_autoSwitchMonitor)
                {
                    _lockedScreen = selectedScreen;
                }
            }
            else if (_lockedScreen != null)
            {
                selectedScreen = _lockedScreen;
            }
            else
            {
                selectedScreen = Screen.PrimaryScreen ?? GetOrderedScreens()[0];
            }

            _dynamicSelectedScreens.Clear();
            _dynamicSelectedScreens.Add(selectedScreen);
            return _dynamicSelectedScreens;
        }

        if (_cachedSelectedScreens != null)
        {
            return _cachedSelectedScreens;
        }

        EnsureSelectedMonitorsValid();

        if (_displaySelectionMode == DisplaySelectionMode.AllDisplays)
        {
            return _cachedSelectedScreens = GetOrderedScreens();
        }

        var selectedNames = _selectedMonitorDeviceNames;

        var chosenScreens = GetOrderedScreens()
            .Where(screen => selectedNames.Contains(screen.DeviceName))
            .ToList();

        if (chosenScreens.Count == 0)
        {
            Screen primary = Screen.PrimaryScreen ?? Screen.AllScreens.First();
            chosenScreens.Add(primary);
        }

        _cachedSelectedScreens = chosenScreens;
        return _cachedSelectedScreens;
    }
}
