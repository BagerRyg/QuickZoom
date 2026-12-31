using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace QuickZoom;

internal sealed partial class TrayContext
{
    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetKeyNameText(int lParam, StringBuilder lpString, int nSize);

    private sealed class Settings
    {
        public int ThemeMode { get; set; } = (int)TrayContext.ThemeMode.AutoSystem;
        public int UiFontSize { get; set; } = (int)TrayContext.UiFontSize.Default;
        public int StepPercent { get; set; } = 30;
        public int MaxPercent { get; set; } = 400;
        public bool MagnificationEnabled { get; set; } = true;
        public bool InvertEnabled { get; set; }
        public bool FollowCursor { get; set; } = true;
        public int DisplaySelectionMode { get; set; } = (int)TrayContext.DisplaySelectionMode.AllDisplays;
        public int ShortcutInputMode { get; set; } = (int)TrayContext.ShortcutInputMode.Both;
        public int EnableKey { get; set; } = (int)Keys.Menu;
        public int Language { get; set; } = -1; // Missing or invalid values use the system language on load.
        public bool InvertColors { get; set; }
        public int InvertKey { get; set; } = (int)Keys.I;
        public int FollowCursorKey { get; set; } = (int)Keys.F;
        public int InvertTrigger { get; set; } = (int)InvertTriggerKind.EnableKeyPlusMiddleClick;
        public bool SmoothZoom { get; set; } = true;
        public bool AutoDisableAt100 { get; set; } = true;
        public int Fps { get; set; } = 120;
        public bool CenterCursor { get; set; }
        public bool SuppressShortcutKeystrokes { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool SuppressAltKeyInOfficeApps { get; set; }
        public bool StrictDataMode { get; set; }
        public bool WiggleSpotlightEnabled { get; set; } = true;
        public bool CursorEnhancementEnabled { get; set; }
        public int CursorScale { get; set; } = 100;
        public int CursorFillColor { get; set; } = unchecked((int)0xFFFFFFFF);
        public int CursorBorderColor { get; set; } = unchecked((int)0xFF000000);
        public bool AutoSwitchMonitor { get; set; } = true;
        public List<string>? SelectedMonitorDeviceNames { get; set; }
        public int ZoomMode { get; set; } = (int)TrayContext.ZoomMode.Fullscreen;
        public int LensSize { get; set; } = 360;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int LensWidth { get; set; }
        public int LensShape { get; set; } = (int)TrayContext.LensShape.Rectangle;
        public int DockPosition { get; set; } = (int)TrayContext.DockPosition.Top;
        public int DockSizePercent { get; set; } = 25;
        public int TrackingMode { get; set; } = (int)QuickZoom.TrackingMode.Automatic;
    }

    internal static bool IsKnownSetting(string name) => typeof(Settings).GetProperty(name) != null;

    private static readonly JsonSerializerOptions SettingsJsonOptions = new() { WriteIndented = true };
    private sealed record SettingsWrite(Settings Value, long Revision);
    private bool _settingsWriterRunning;
    private volatile bool _preserveUnreadableSettings;

    private void ApplySettingsModel(Settings s)
    {
        _stepPercent = Math.Clamp(s.StepPercent, 1, 200);
        _maxPercent = Math.Clamp(s.MaxPercent, 150, 750);
        _themeMode = Enum.IsDefined(typeof(ThemeMode), s.ThemeMode)
            ? (ThemeMode)s.ThemeMode
            : ThemeMode.AutoSystem;
        _uiFontSize = Enum.IsDefined(typeof(UiFontSize), s.UiFontSize)
            ? (UiFontSize)s.UiFontSize
            : UiFontSize.Default;
        ApplyUiFontScale();
        _enabled = s.MagnificationEnabled;
        _invertEnabled = s.InvertEnabled;
        _followCursor = s.FollowCursor;
        _displaySelectionMode = Enum.IsDefined(typeof(DisplaySelectionMode), s.DisplaySelectionMode)
            ? (DisplaySelectionMode)s.DisplaySelectionMode
            : DisplaySelectionMode.AllDisplays;
        _autoSwitchMonitor = s.AutoSwitchMonitor;
        _shortcutInputMode = Enum.IsDefined(typeof(ShortcutInputMode), s.ShortcutInputMode)
            ? (ShortcutInputMode)s.ShortcutInputMode
            : ShortcutInputMode.Both;
        (_enableKey, _invertKey, _followCursorKey) = NormalizeShortcuts(s.EnableKey, s.InvertKey, s.FollowCursorKey);
        _language = Enum.IsDefined(typeof(UiLanguage), s.Language)
            ? (UiLanguage)s.Language
            : UiText.GetDefaultLanguage();
        _invertColors = s.InvertColors;
        _invertTrigger = Enum.IsDefined(typeof(InvertTriggerKind), s.InvertTrigger)
            ? (InvertTriggerKind)s.InvertTrigger
            : InvertTriggerKind.EnableKeyPlusMiddleClick;
        _smoothZoom = s.SmoothZoom;
        _autoDisableAt100 = s.AutoDisableAt100;
        _fps = NormalizeFpsSetting(s.Fps);
        _centerCursor = s.CenterCursor;
        _suppressShortcutKeystrokes = s.SuppressShortcutKeystrokes || s.SuppressAltKeyInOfficeApps;
        _strictDataMode = s.StrictDataMode;
        if (_strictDataMode && !_screenshotMode && !_setupPracticeMode) ErrorLog.Stop();
        _debugLoggingEnabled = !_strictDataMode && ErrorLog.IsEnabled;
        _wiggleSpotlightEnabled = s.WiggleSpotlightEnabled;
        _cursorEnhancementEnabled = s.CursorEnhancementEnabled;
        _cursorScale = NormalizeCursorScale(s.CursorScale);
        _cursorFillColorArgb = NormalizeCursorColor(s.CursorFillColor, Color.White);
        _cursorBorderColorArgb = NormalizeCursorColor(s.CursorBorderColor, Color.Black);
        _zoomMode = Enum.IsDefined(typeof(ZoomMode), s.ZoomMode) ? (ZoomMode)s.ZoomMode : ZoomMode.Fullscreen;
        _lensSize = NormalizeLensSize(s.LensSize > 0 ? s.LensSize : s.LensWidth);
        _lensShape = Enum.IsDefined(typeof(LensShape), s.LensShape) ? (LensShape)s.LensShape : LensShape.Rectangle;
        _dockPosition = Enum.IsDefined(typeof(DockPosition), s.DockPosition) ? (DockPosition)s.DockPosition : DockPosition.Top;
        _dockSizePercent = NormalizeDockSizePercent(s.DockSizePercent);
        _trackingMode = Enum.IsDefined(typeof(TrackingMode), s.TrackingMode) ? (TrackingMode)s.TrackingMode : TrackingMode.Automatic;
        ResetActivityTracking();
        if (!_invertEnabled)
        {
            _invertColors = false;
        }

        _enableKeyPressed = false;
        _invertKeyPressed = false;
        _followCursorKeyPressed = false;
        _zoomModeCycleKeyPressed = false;
        _leftMouseButtonPressed = false;
        _rightMouseButtonPressed = false;
        _zoomModeMouseChordTriggered = false;
        _suppressLeftMouseButtonUp = false;
        _suppressRightMouseButtonUp = false;
        _controlKeyPressed = false;
        _altGrPressed = false;
        ResetTrackedModifierKeys();
        ResetEnableKeySuppressionState();
        _suppressedShortcutKeyUps.Clear();
        _wheelDeltaRemainder = 0;
        _pendingExitConfirmation = false;
        _lockedScreen = null;

        _selectedMonitorDeviceNames.Clear();
        foreach (string name in (s.SelectedMonitorDeviceNames ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            _selectedMonitorDeviceNames.Add(name);
        }

        EnsureSelectedMonitorsValid();
        ApplyThemePreference(force: true);
        ApplyFps();
        UpdateFollowTimerState();
    }

    private void LoadSettings()
    {
        _settingsLoadFailed = false;
        try
        {
            // Reading preferences must not require profile-write permission or
            // access to the elevated process's linked standard-user token.
            LocalStorage.RequireLocalPath(_settingsPath);

            if (!File.Exists(_settingsPath))
            {
                _language = UiText.GetDefaultLanguage();
                return;
            }

            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_settingsPath));
            if (s == null)
            {
                throw new JsonException("The settings file must contain an object.");
            }

            ApplySettingsModel(s);
        }
        catch (Exception ex)
        {
            _settingsLoadFailed = true;
            ErrorLog.Write("LoadSettings", ex);
            TryApplyDefaultSettingsAfterLoadFailure();
        }
    }

    private void TryApplyDefaultSettingsAfterLoadFailure()
    {
        try
        {
            ApplySettingsModel(new Settings());
        }
        catch (Exception ex)
        {
            ErrorLog.WriteThrottled("LoadSettings.DefaultFallback", ex);
        }
    }

    private void SaveSettings()
    {
        if (_screenshotMode || _setupPracticeMode || _settingsLoadFailed)
        {
            return;
        }

        Settings snapshot = CreateSettingsSnapshot();
        lock (_settingsSaveSync)
        {
            _pendingSettingsSave = new SettingsWrite(snapshot, ++_settingsSaveRevision);
        }

        void ScheduleSave()
        {
            if (_settingsSaveTimer == null)
            {
                _settingsSaveTimer = new System.Windows.Forms.Timer { Interval = 400 };
                _settingsSaveTimer.Tick += OnSettingsSaveTimerTick;
            }

            _settingsSaveTimer.Stop();
            _settingsSaveTimer.Start();
        }

        if (_uiInvoker != null && !_uiInvoker.IsDisposed && _uiInvoker.InvokeRequired)
        {
            _uiInvoker.BeginInvoke((MethodInvoker)ScheduleSave);
        }
        else
        {
            ScheduleSave();
        }
    }

    private void OnSettingsSaveTimerTick(object? sender, EventArgs e) => QueueSettingsSave();

    private void QueueSettingsSave()
    {
        _settingsSaveTimer?.Stop();
        lock (_settingsSaveSync)
        {
            if (_screenshotMode || _setupPracticeMode)
            {
                _pendingSettingsSave = null;
                return;
            }
            if (_settingsLoadFailed || _pendingSettingsSave == null || _settingsWriterRunning) return;
            _settingsWriterRunning = true;
            _settingsSaveTask = Task.Run(DrainSettingsWrites);
        }
    }

    // At most one writer and one waiting snapshot. Never hold the UI's queue
    // lock across file access. Leave a failed revision pending for an explicit retry.
    private void DrainSettingsWrites()
    {
        while (true)
        {
            SettingsWrite? snapshot;
            lock (_settingsSaveSync) snapshot = _pendingSettingsSave;
            if (snapshot != null) WriteSettingsSnapshot(snapshot);
            lock (_settingsSaveSync)
            {
                if (_pendingSettingsSave != null && snapshot != null &&
                    _pendingSettingsSave.Revision > snapshot.Revision) continue;
                _settingsWriterRunning = false;
                return;
            }
        }
    }

    // Shutdown only, after releasing input and restoring the desktop. On a
    // storage timeout the last committed preferences remain recoverable.
    private void FlushSettingsSave()
    {
        QueueSettingsSave();
        try
        {
            if (_settingsSaveTask?.Wait(TimeSpan.FromSeconds(2)) == false)
                ErrorLog.WriteThrottled("SaveSettings.FlushTimeout", "Settings are still pending.");
        }
        catch (AggregateException ex)
        {
            ErrorLog.WriteThrottled("SaveSettings.FlushWait", ex);
        }
    }

    private Settings CreateSettingsSnapshot()
    {
        return new Settings
        {
            ThemeMode = (int)_themeMode,
            UiFontSize = (int)_uiFontSize,
            StepPercent = _stepPercent,
            MaxPercent = _maxPercent,
            MagnificationEnabled = _enabled,
            InvertEnabled = _invertEnabled,
            FollowCursor = _followCursor,
            DisplaySelectionMode = (int)_displaySelectionMode,
            AutoSwitchMonitor = _autoSwitchMonitor,
            ShortcutInputMode = (int)_shortcutInputMode,
            EnableKey = (int)_enableKey,
            Language = (int)_language,
            InvertColors = _invertColors,
            InvertKey = (int)_invertKey,
            FollowCursorKey = (int)_followCursorKey,
            InvertTrigger = (int)_invertTrigger,
            SmoothZoom = _smoothZoom,
            AutoDisableAt100 = _autoDisableAt100,
            Fps = _fps,
            CenterCursor = _centerCursor,
            SuppressShortcutKeystrokes = _suppressShortcutKeystrokes,
            StrictDataMode = _strictDataMode,
            WiggleSpotlightEnabled = _wiggleSpotlightEnabled,
            CursorEnhancementEnabled = _cursorEnhancementEnabled,
            CursorScale = _cursorScale,
            CursorFillColor = _cursorFillColorArgb,
            CursorBorderColor = _cursorBorderColorArgb,
            SelectedMonitorDeviceNames = _selectedMonitorDeviceNames.ToList(),
            ZoomMode = (int)_zoomMode,
            LensSize = _lensSize,
            LensShape = (int)_lensShape,
            DockPosition = (int)_dockPosition,
            DockSizePercent = _dockSizePercent,
            TrackingMode = (int)_trackingMode
        };
    }

    private static int NormalizeFpsSetting(int fps)
    {
        if (fps == UnlimitedFps || fps > _fpsOptions[^1])
        {
            return UnlimitedFps;
        }

        return _fpsOptions.Contains(fps) ? fps : _fpsOptions[0];
    }

    internal static (Keys Enable, Keys Invert, Keys Follow) NormalizeShortcuts(int enable, int invert, int follow)
    {
        // Older versions saved conflicting choices. Keep the activation binding
        // and repair only invalid or duplicate actions with unused defaults.
        Keys activation = IsSupportedShortcutKey((Keys)enable) ? (Keys)enable : Keys.Menu;
        Keys inversion = Choose((Keys)invert, Keys.I, activation);
        Keys following = Choose((Keys)follow, Keys.F, activation, inversion);
        return (activation, inversion, following);

        static Keys Choose(Keys requested, Keys fallback, Keys first, Keys second = Keys.None)
        {
            bool Available(Keys key) => !IsReservedShortcut(first, key) &&
                                        ShortcutKeyConflictId(key) != ShortcutKeyConflictId(first) &&
                                        ShortcutKeyConflictId(key) != ShortcutKeyConflictId(second);
            if (IsSupportedShortcutKey(requested) && Available(requested)) return requested;
            if (Available(fallback)) return fallback;
            return new[] { Keys.Menu, Keys.I, Keys.F, Keys.M, Keys.G }.First(Available);
        }
    }

    private static int NormalizeLensSize(int size)
    {
        int clamped = Math.Clamp(size, 100, 1400);
        if (clamped >= 1400)
        {
            return 1400;
        }

        return 100 + (int)Math.Round((clamped - 100) / 40.0, MidpointRounding.AwayFromZero) * 40;
    }

    private static int NormalizeDockSizePercent(int sizePercent)
    {
        int clamped = Math.Clamp(sizePercent, 10, 50);
        return 10 + (int)Math.Round((clamped - 10) / 5.0) * 5;
    }

    private void WriteSettingsSnapshot(SettingsWrite snapshot)
    {
        if (_screenshotMode || _setupPracticeMode || _settingsLoadFailed)
        {
            return;
        }

        try
        {
            lock (_settingsWriteSync)
            {
                // A delayed worker must not overwrite a newer save or shutdown flush.
                if (snapshot.Revision <= _settingsWrittenRevision) return;
                string json = JsonSerializer.Serialize(snapshot.Value, SettingsJsonOptions);
                if (_preserveUnreadableSettings)
                {
                    FilePersistence.ReplaceUnreadableSettings(_settingsPath, json);
                    _preserveUnreadableSettings = false;
                }
                else
                {
                    FilePersistence.WriteAllTextAtomic(_settingsPath, json);
                }
                _settingsWrittenRevision = snapshot.Revision;
                lock (_settingsSaveSync)
                {
                    if (_pendingSettingsSave?.Revision <= snapshot.Revision)
                        _pendingSettingsSave = null;
                }
                Interlocked.Exchange(ref _settingsSaveFailureNotified, 0);
            }
        }
        catch (Exception ex)
        {
            lock (_settingsWriteSync)
            {
                if (snapshot.Revision <= _settingsWrittenRevision) return;
                lock (_settingsSaveSync)
                {
                    // Keep the latest edit for the next save/close retry.
                    if (_pendingSettingsSave == null || _pendingSettingsSave.Revision < snapshot.Revision)
                        _pendingSettingsSave = snapshot;
                }
            }
            ErrorLog.Write("SaveSettings", ex);
            if (Interlocked.Exchange(ref _settingsSaveFailureNotified, 1) == 0)
                RunOnUiThread("SaveSettings.Warning", () =>
                {
                    if (!_runtimeStopped)
                        StartupDialogs.ShowWarning(L("Common.AppName"), L("Settings.SaveFailedTitle"), L("Settings.SaveFailedBody"));
                });
        }
    }

    private void ResetSettingsToDefaults()
    {
        if (!_screenshotMode && !_setupPracticeMode) ErrorLog.Stop();
        if (_settingsLoadFailed) _preserveUnreadableSettings = true;
        ApplySettingsModel(new Settings());
        _settingsLoadFailed = false;
        _animAnchorValid = false;
        _animTimer?.Stop();
        _zoomPercent = 100;
        _animTargetPercent = 100;
        DisableMagAndReset();
        ApplyCursorEnhancementIfNeeded();
        SaveSettings();
        QueueSettingsSave();
        RefreshMenuAndTrayUi(rebuildPopup: true);

        if (_settingsWindow != null && !_settingsWindow.IsDisposed)
        {
            RefreshSettingsWindow(SettingsPage.General);
        }
    }

    private static int NormalizeCursorColor(int argb, Color fallback)
    {
        Color color = Color.FromArgb(argb);
        return color.A == 0 ? fallback.ToArgb() : Color.FromArgb(255, color).ToArgb();
    }

    private static int NormalizeCursorScale(int scale)
    {
        if (scale >= 1 && scale <= 5)
        {
            scale *= 100;
        }

        return Math.Clamp(scale, CursorScaleMinimum, CursorScaleMaximum);
    }

    private string KeyLabel(Keys key)
    {
        return key switch
        {
            Keys.XButton1 => L("Common.MouseButton", 4),
            Keys.XButton2 => L("Common.MouseButton", 5),
            Keys.ControlKey => L("Common.KeyCtrl"),
            Keys.Menu => L("Common.KeyAlt"),
            Keys.RMenu => L("Common.KeyAltGr"),
            Keys.ShiftKey => L("Common.KeyShift"),
            Keys.LWin or Keys.RWin => L("Common.KeyWin"),
            (Keys)FnVirtualKey => L("Common.KeyFn"),
            Keys.Enter or Keys.Return => L("Common.KeyEnter"),
            Keys.Oemcomma => ",",
            Keys.OemPeriod => ".",
            Keys.OemMinus or Keys.Subtract => "-",
            _ => TryGetNativeKeyLabel(key) ?? key.ToString()
        };
    }

    private static string? TryGetNativeKeyLabel(Keys key)
    {
        if (!IsOemKey(key))
        {
            return null;
        }

        uint scanCode = MapVirtualKey((uint)key, 0);
        if (scanCode == 0)
        {
            return null;
        }

        var buffer = new StringBuilder(32);
        int length = GetKeyNameText((int)(scanCode << 16), buffer, buffer.Capacity);
        string label = length > 0 ? buffer.ToString() : string.Empty;
        return string.IsNullOrWhiteSpace(label) ? null : label;
    }

    private static bool IsOemKey(Keys key)
    {
        return key is Keys.Oem1 or Keys.Oem3 or Keys.Oem4 or Keys.Oem5 or Keys.Oem6 or Keys.Oem7 or Keys.Oem8 or Keys.Oem102;
    }

    private string ShortcutInputModeLabel(ShortcutInputMode mode) => mode switch
    {
        ShortcutInputMode.KeyboardOnly => L("Settings.ShortcutModeKeyboardOnly"),
        ShortcutInputMode.MouseOnly => L("Settings.ShortcutModeMouseOnly"),
        _ => L("Settings.ShortcutModeBoth")
    };

    private void ApplyUiFontScale()
    {
        ControlDrawing.UiFontScale = _uiFontSize switch
        {
            UiFontSize.Large => 1.14f,
            UiFontSize.ExtraLarge => 1.28f,
            _ => 1f
        };
    }

    private string UiFontSizeLabel(UiFontSize size) => size switch
    {
        UiFontSize.Large => L("Settings.FontSizeLarge"),
        UiFontSize.ExtraLarge => L("Settings.FontSizeExtraLarge"),
        _ => L("Settings.FontSizeDefault")
    };

    private string[] BuildUiFontSizeItems() =>
    [
        L("Settings.FontSizeDefault"),
        L("Settings.FontSizeLarge"),
        L("Settings.FontSizeExtraLarge")
    ];

    private UiFontSize ParseUiFontSize(string value)
    {
        if (string.Equals(value, L("Settings.FontSizeLarge"), StringComparison.Ordinal))
        {
            return UiFontSize.Large;
        }

        if (string.Equals(value, L("Settings.FontSizeExtraLarge"), StringComparison.Ordinal))
        {
            return UiFontSize.ExtraLarge;
        }

        return UiFontSize.Default;
    }

    private ShortcutInputMode ParseShortcutInputMode(string value)
    {
        if (string.Equals(value, L("Settings.ShortcutModeKeyboardOnly"), StringComparison.Ordinal))
        {
            return ShortcutInputMode.KeyboardOnly;
        }

        if (string.Equals(value, L("Settings.ShortcutModeMouseOnly"), StringComparison.Ordinal))
        {
            return ShortcutInputMode.MouseOnly;
        }

        return ShortcutInputMode.Both;
    }

    private bool KeyboardShortcutsAllowed() => _shortcutInputMode != ShortcutInputMode.MouseOnly;

    private bool MouseShortcutsAllowed() => _shortcutInputMode != ShortcutInputMode.KeyboardOnly;

    private string[] BuildShortcutModeItems() =>
    [
        L("Settings.ShortcutModeBoth"),
        L("Settings.ShortcutModeKeyboardOnly"),
        L("Settings.ShortcutModeMouseOnly")
    ];
}
