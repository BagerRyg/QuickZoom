using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace QuickZoom;

internal sealed partial class TrayContext
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MBUTTONUP = 0x0208;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_XBUTTONUP = 0x020C;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_EXTENDED = 0x01;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private static readonly IntPtr ShortcutReplayExtraInfo = new(unchecked((long)0x515A535550505245UL));
    private readonly HashSet<int> _pressedEnableKeys = new();
    private readonly HashSet<int> _pressedControlKeys = new();
    private readonly HashSet<int> _expiredActivationUps = new();
    private System.Windows.Forms.Timer? _activationTimer;
    private bool _activationCheckPosted;
    private long _lastActivationUse;
    private Func<Array, uint>? _shortcutInputSender = null;
    private Func<Keys, bool>? _captureSideButton;
    private Keys _heldActivationButton;
    private bool _activationButtonUsed;
    private int? _pendingZoomPercent;
    private ZoomMode? _pendingZoomMode;
    private bool _pendingInvertToggle;
    private bool _magnifierUpdatePosted;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint cInputs, INPUT[] pInputs, int cbSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public int mouseData;
        public int flags;
        public int time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mouse;
        [FieldOffset(0)] public KEYBDINPUT keyboard;
        [FieldOffset(0)] public HARDWAREINPUT hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    private void InstallHook()
    {
        _proc = HookCallback;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), L("Error.MouseHookFailed"));
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private void InstallKeyboardHook()
    {
        _activationTimer = new System.Windows.Forms.Timer { Interval = 125 };
        _activationTimer.Tick += (_, _) => ReconcileActivation(Environment.TickCount64,
            static key => GetAsyncKeyState(key) < 0);
        _kbdProc = KeyboardHookCallback;
        _kbdHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbdProc, GetModuleHandle(null), 0);
        if (_kbdHook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), L("Error.KeyboardHookFailed"));
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (_runtimeStopped || _emergencyExit?.Requested == true) return CallNextHookEx(_hook, nCode, wParam, lParam);
        try
        {
            return HookCallbackCore(nCode, wParam, lParam);
        }
        catch (Exception ex)
        {
            _wheelDeltaRemainder = 0;
            _leftMouseButtonPressed = false;
            _rightMouseButtonPressed = false;
            _zoomModeMouseChordTriggered = false;
            _suppressLeftMouseButtonUp = false;
            _suppressRightMouseButtonUp = false;
            ResetMouseActivation();
            ErrorLog.WriteThrottled("MouseHook", ex);
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }

    private IntPtr HookCallbackCore(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = wParam.ToInt32();
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (data.dwExtraInfo == ShortcutReplayExtraInfo)
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            Point point = new(data.pt.X, data.pt.Y);
            ObserveTrackingPointer(message, point);
            if (message == WM_MOUSEMOVE && _wiggleSpotlightEnabled)
            {
                RecordCursorMovementForSpotlight(point);
            }

            if (TryHandleZoomModeMouseChord(message))
            {
                return (IntPtr)1;
            }

            if (message is WM_XBUTTONDOWN or WM_XBUTTONUP &&
                HandleSideButton(SideButtonFromData(data.mouseData), message == WM_XBUTTONDOWN))
                return (IntPtr)1;

            if (message == WM_MBUTTONUP && _suppressedShortcutKeyUps.Remove((int)Keys.MButton))
                return (IntPtr)1;

            if (message == WM_MBUTTONDOWN && _invertEnabled && MouseShortcutsAllowed() && _enableKeyPressed)
            {
                MarkEnableKeyUsedByQuickZoom();
                if (_suppressedShortcutKeyUps.Add((int)Keys.MButton))
                    QueueMagnifierUpdate(invert: true);
                return (IntPtr)1;
            }

            if (message == WM_MOUSEWHEEL)
            {
                if (_enabled && _enableKeyPressed && MouseShortcutsAllowed())
                {
                    int wheelDelta = (short)((data.mouseData >> 16) & 0xFFFF);
                    _wheelDeltaRemainder += wheelDelta;
                    int detents = _wheelDeltaRemainder / 120;
                    _wheelDeltaRemainder %= 120;
                    detents = Math.Max(-3, Math.Min(3, detents));

                    MarkEnableKeyUsedByQuickZoom();
                    QueueMagnifierUpdate(detents);
                    return (IntPtr)1;
                }

                _wheelDeltaRemainder = 0;
            }
        }

        if (!_enabled && !_invertEnabled)
        {
            _wheelDeltaRemainder = 0;
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (_runtimeStopped || _emergencyExit?.Requested == true) return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
        try
        {
            IntPtr result = KeyboardHookCallbackCore(nCode, wParam, lParam);
            ObserveTrackingKeyboard(nCode, wParam, lParam, result);
            return result;
        }
        catch (Exception ex)
        {
            ResetTrackedModifierKeys();
            _invertKeyPressed = false;
            _followCursorKeyPressed = false;
            _zoomModeCycleKeyPressed = false;
            _controlKeyPressed = false;
            _altGrPressed = false;
            ResetEnableKeySuppressionState();
            _suppressedShortcutKeyUps.Clear();
            _wheelDeltaRemainder = 0;
            ErrorLog.WriteThrottled("KeyboardHook", ex);
            return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
        }
    }

    private IntPtr KeyboardHookCallbackCore(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
        }

        int message = wParam.ToInt32();
        var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
        int vk = (int)data.vkCode;
        if (data.dwExtraInfo == ShortcutReplayExtraInfo)
        {
            return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
        }

        if (message == WM_KEYDOWN || message == WM_SYSKEYDOWN)
        {
            _expiredActivationUps.Remove(vk);
            // Never bypass an activation release just because focus changed.
            if ((_captureSideButton != null || vk == (int)Keys.PrintScreen) && IsQuickZoomForeground() &&
                !_pressedEnableKeys.Contains(vk) && !_suppressedShortcutKeyUps.Contains(vk))
                return CallNextHookEx(_kbdHook, nCode, wParam, lParam);

            // Windows cannot see a withheld Ctrl or Shift. Deliver the emergency
            // signal to the same independent listener in this one case.
            if (vk == (int)Keys.F11 && _emergencyExit != null)
            {
                bool withheld = _enableKeyDownSuppressed && !_replayedEnableKeyDown;
                bool ctrl = withheld && IsControlKey(_suppressedEnableVirtualKey);
                bool shift = withheld && IsEnableKeyMatch(Keys.ShiftKey, _suppressedEnableVirtualKey);
                if ((ctrl || GetAsyncKeyState((int)Keys.ControlKey) < 0) &&
                    (shift || GetAsyncKeyState((int)Keys.ShiftKey) < 0))
                {
                    if (!ctrl && !shift) return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
                    _emergencyExit.RequestFromHook();
                    return (IntPtr)1;
                }
            }

            if (IsControlKey(vk))
            {
                _pressedControlKeys.Add(vk);
                _controlKeyPressed = true;
            }

            if (vk == (int)Keys.RMenu && _controlKeyPressed)
            {
                _altGrPressed = true;
                if (TryReplaySuppressedEnableKeyWith(data))
                {
                    return (IntPtr)1;
                }

                return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
            }

            if (_altGrPressed)
            {
                if (_suppressedShortcutKeyUps.Contains(vk))
                {
                    return (IntPtr)1;
                }

                return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
            }

            if (_controlKeyPressed &&
                IsAltEnableKey() &&
                IsEnableKeyMatch(_enableKey, vk))
            {
                return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
            }

            if (IsEnableKeyMatch(_enableKey, vk))
            {
                bool firstKeyDown = _pressedEnableKeys.Add(vk);
                BeginActivation();

                if (_suppressShortcutKeystrokes)
                {
                    if (_enableKeyDownSuppressed && vk != _suppressedEnableVirtualKey)
                    {
                        // Suppression belongs to one physical key. Preserve the
                        // other modifier's own down/up pair and track both sides.
                        if (!_enableKeyUsedByQuickZoom)
                        {
                            _ = TryReplaySuppressedEnableKeyDown();
                        }

                        return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
                    }

                    if (!_enableKeyDownSuppressed && firstKeyDown)
                    {
                        BeginEnableKeySuppression(data);
                    }
                    else if (!firstKeyDown &&
                             !_enableKeyUsedByQuickZoom &&
                             !_replayedEnableKeyDown &&
                             TryReplaySuppressedEnableKeyDown())
                    {
                        return (IntPtr)1;
                    }

                    if (_enableKeyDownSuppressed && !_replayedEnableKeyDown)
                    {
                        return (IntPtr)1;
                    }
                }
            }

            bool zoomModeCyclePressed = KeyboardShortcutsAllowed() &&
                                        _enableKeyPressed &&
                                        !IsEnableKeyMatch(_enableKey, vk) &&
                                        vk == (int)Keys.Z;
            if (zoomModeCyclePressed)
            {
                if (!_zoomModeCycleKeyPressed)
                {
                    _zoomModeCycleKeyPressed = true;
                    QueueZoomModeCycle();
                }

                MarkEnableKeyUsedByQuickZoom();
                _suppressedShortcutKeyUps.Add(vk);
                return (IntPtr)1;
            }

            if (_enableKeyPressed && IsProtectedAltShortcut(vk))
            {
                if (TryReplaySuppressedEnableKeyWith(data))
                {
                    return (IntPtr)1;
                }

                return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
            }

            bool invertKeyPressed = _invertEnabled &&
                                    KeyboardShortcutsAllowed() &&
                                    !IsEnableKeyMatch(_enableKey, vk) &&
                                    IsInvertKeyMatch(vk) &&
                                    _enableKeyPressed;

            if (invertKeyPressed)
            {
                if (!_invertKeyPressed)
                {
                    _invertKeyPressed = true;
                    QueueMagnifierUpdate(invert: true);
                }

                MarkEnableKeyUsedByQuickZoom();
                _suppressedShortcutKeyUps.Add(vk);
                return (IntPtr)1;
            }

            bool followCursorTogglePressed = KeyboardShortcutsAllowed() &&
                                             !IsEnableKeyMatch(_enableKey, vk) &&
                                             IsFollowCursorKeyMatch(vk) &&
                                             _enableKeyPressed;

            if (followCursorTogglePressed)
            {
                if (!_followCursorKeyPressed)
                {
                    _followCursorKeyPressed = true;
                    SetFollowCursor(!_followCursor);
                }

                MarkEnableKeyUsedByQuickZoom();
                _suppressedShortcutKeyUps.Add(vk);
                return (IntPtr)1;
            }

            if (_enabled && _enableKeyPressed && KeyboardShortcutsAllowed())
            {
                const int VK_OEM_PLUS = 0xBB;
                const int VK_OEM_MINUS = 0xBD;
                const int VK_ADD = 0x6B;
                const int VK_SUBTRACT = 0x6D;

                if (vk == VK_OEM_PLUS || vk == VK_ADD)
                {
                    MarkEnableKeyUsedByQuickZoom();
                    _suppressedShortcutKeyUps.Add(vk);
                    QueueMagnifierUpdate(+1);
                    return (IntPtr)1;
                }

                if (vk == VK_OEM_MINUS || vk == VK_SUBTRACT)
                {
                    MarkEnableKeyUsedByQuickZoom();
                    _suppressedShortcutKeyUps.Add(vk);
                    QueueMagnifierUpdate(-1);
                    return (IntPtr)1;
                }
            }

            // A shortcut key remains ours until its physical release, even if
            // the enable key was released first or shortcuts were disabled.
            if (_suppressedShortcutKeyUps.Contains(vk))
            {
                return (IntPtr)1;
            }

            if (_enableKeyPressed &&
                _enableKeyDownSuppressed &&
                !_enableKeyUsedByQuickZoom &&
                !_replayedEnableKeyDown &&
                TryReplaySuppressedEnableKeyWith(data))
            {
                return (IntPtr)1;
            }
        }
        else if (message == WM_KEYUP || message == WM_SYSKEYUP)
        {
            if (_expiredActivationUps.Remove(vk)) return (IntPtr)1;
            if (vk == (int)Keys.RMenu && _altGrPressed)
            {
                _altGrPressed = false;
            }

            if (IsControlKey(vk))
            {
                _pressedControlKeys.Remove(vk);
                _controlKeyPressed = _pressedControlKeys.Count > 0;
            }

            if (IsEnableKeyMatch(_enableKey, vk))
            {
                _pressedEnableKeys.Remove(vk);
                _enableKeyPressed = _pressedEnableKeys.Count > 0;
                if (!_enableKeyPressed)
                {
                    _wheelDeltaRemainder = 0;
                }

                if (_enableKeyDownSuppressed && vk == _suppressedEnableVirtualKey)
                {
                    if (!_replayedEnableKeyDown && !_enableKeyUsedByQuickZoom)
                    {
                        _ = TryReplaySuppressedEnableKeyPress();
                    }

                    // A partial tap replay inserted only key-down. Let this
                    // physical key-up complete it instead of leaving it stuck.
                    bool suppressKeyUp = !_replayedEnableKeyDown;
                    ResetEnableKeySuppressionState();
                    if (suppressKeyUp)
                    {
                        return (IntPtr)1;
                    }
                }
            }

            if (_suppressedShortcutKeyUps.Remove(vk))
            {
                if (IsInvertKeyMatch(vk))
                {
                    _invertKeyPressed = false;
                }

                if (IsFollowCursorKeyMatch(vk))
                {
                    _followCursorKeyPressed = false;
                }

                if (vk == (int)Keys.Z)
                {
                    _zoomModeCycleKeyPressed = false;
                }

                return (IntPtr)1;
            }
        }

        return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
    }

    private static bool IsEnableKeyMatch(Keys enableKey, int vk)
    {
        return enableKey switch
        {
            Keys.ControlKey => vk == (int)Keys.ControlKey || vk == (int)Keys.LControlKey || vk == (int)Keys.RControlKey,
            Keys.Menu => vk == (int)Keys.Menu || vk == (int)Keys.LMenu || vk == (int)Keys.RMenu,
            Keys.ShiftKey => vk == (int)Keys.ShiftKey || vk == (int)Keys.LShiftKey || vk == (int)Keys.RShiftKey,
            Keys.LWin => vk == (int)Keys.LWin || vk == (int)Keys.RWin,
            Keys.RWin => vk == (int)Keys.LWin || vk == (int)Keys.RWin,
            _ => vk == (int)enableKey
        };
    }

    private static bool IsControlKey(int vk)
    {
        return vk == (int)Keys.ControlKey || vk == (int)Keys.LControlKey || vk == (int)Keys.RControlKey;
    }

    private bool IsAltEnableKey()
    {
        return _enableKey == Keys.Menu || _enableKey == Keys.LMenu || _enableKey == Keys.RMenu;
    }

    private bool IsProtectedAltShortcut(int vk)
    {
        return IsAltEnableKey() &&
               (vk == (int)Keys.F4 || (vk == (int)Keys.Delete && _controlKeyPressed));
    }

    private void BeginEnableKeySuppression(KBDLLHOOKSTRUCT data)
    {
        _enableKeyDownSuppressed = true;
        _enableKeyUsedByQuickZoom = false;
        _replayedEnableKeyDown = false;
        _suppressedEnableVirtualKey = (int)data.vkCode;
        _suppressedEnableScanCode = (int)data.scanCode;
        _suppressedEnableExtended = (data.flags & LLKHF_EXTENDED) != 0;
    }

    private void BeginActivation()
    {
        _enableKeyPressed = true;
        _lastActivationUse = Environment.TickCount64;
        if (_activationTimer is not { Enabled: false } || _activationCheckPosted) return;
        // Starting a WinForms timer can create a native window.
        _uiInvoker.BeginInvoke((MethodInvoker)(() =>
        {
            _activationCheckPosted = false;
            if (!_runtimeStopped && _enableKeyPressed) _activationTimer?.Start();
        }));
        _activationCheckPosted = true;
    }

    // Low-level hooks run before Windows updates asynchronous key state. Check
    // on a later timer tick, and only while a shortcut activation is held.
    private void ReconcileActivation(long now, Func<int, bool> isDown)
    {
        if (!_enableKeyPressed || _runtimeStopped)
        {
            _activationTimer?.Stop();
            return;
        }

        // A withheld down may never be visible to GetAsyncKeyState. Give the
        // user time to complete an action but never keep capturing clicks on
        // the strength of an unobservable, idle press indefinitely.
        bool expired = now - _lastActivationUse >= 5000;
        if (_heldActivationButton != Keys.None)
        {
            if (expired && !isDown((int)_heldActivationButton))
                EndActivation();
            return;
        }
        if (_pressedEnableKeys.Count == 0)
        {
            EndActivation();
            return;
        }

        int released = 0;
        foreach (int key in _pressedEnableKeys)
        {
            bool withheld = _enableKeyDownSuppressed && !_replayedEnableKeyDown &&
                            key == _suppressedEnableVirtualKey;
            if ((!withheld || expired) && !isDown(key))
            {
                released = key;
                break;
            }
        }
        if (released == 0) return;
        _pressedEnableKeys.Remove(released);
        _pressedControlKeys.Remove(released);
        _controlKeyPressed = _pressedControlKeys.Count > 0;
        if (_enableKeyDownSuppressed && released == _suppressedEnableVirtualKey)
        {
            if (!_replayedEnableKeyDown) _expiredActivationUps.Add(released);
            ResetEnableKeySuppressionState();
        }
        if (_pressedEnableKeys.Count == 0) EndActivation();
    }

    private void EndActivation()
    {
        if (_enableKeyDownSuppressed && !_replayedEnableKeyDown)
            _expiredActivationUps.Add(_suppressedEnableVirtualKey);
        if (_heldActivationButton != Keys.None)
            _expiredActivationUps.Add((int)_heldActivationButton);
        ResetEnableKeySuppressionState();
        ResetMouseActivation();
        _pressedEnableKeys.Clear();
        _enableKeyPressed = false;
        _wheelDeltaRemainder = 0;
        _activationTimer?.Stop();
    }

    private void MarkEnableKeyUsedByQuickZoom()
    {
        _lastActivationUse = Environment.TickCount64;
        if (_heldActivationButton != Keys.None) _activationButtonUsed = true;
        if (_enableKeyDownSuppressed)
        {
            _enableKeyUsedByQuickZoom = true;
        }
    }

    private void ResetEnableKeySuppressionState()
    {
        _enableKeyDownSuppressed = false;
        _enableKeyUsedByQuickZoom = false;
        _replayedEnableKeyDown = false;
        _suppressedEnableVirtualKey = 0;
        _suppressedEnableScanCode = 0;
        _suppressedEnableExtended = false;
    }

    private void ResetTrackedModifierKeys()
    {
        ResetMouseActivation();
        ClearPendingMagnifierUpdate();
        _pressedEnableKeys.Clear();
        _pressedControlKeys.Clear();
        _enableKeyPressed = false;
        _controlKeyPressed = false;
        _altGrPressed = false;
    }

    private bool TryReplaySuppressedEnableKeyDown()
    {
        if (!_enableKeyDownSuppressed || _replayedEnableKeyDown)
        {
            return false;
        }

        uint sent = SendShortcutInputs(CreateKeyboardInput(
            _suppressedEnableVirtualKey,
            _suppressedEnableScanCode,
            _suppressedEnableExtended,
            keyUp: false));
        if (sent > 0)
        {
            _replayedEnableKeyDown = true;
        }

        return sent == 1;
    }

    private bool TryReplaySuppressedEnableKeyWith(KBDLLHOOKSTRUCT currentKey)
    {
        if (!_enableKeyDownSuppressed || _replayedEnableKeyDown || _enableKeyUsedByQuickZoom)
        {
            return false;
        }

        uint sent = SendShortcutInputs(
            CreateKeyboardInput(
                _suppressedEnableVirtualKey,
                _suppressedEnableScanCode,
                _suppressedEnableExtended,
                keyUp: false),
            CreateKeyboardInput(
                (int)currentKey.vkCode,
                (int)currentKey.scanCode,
                (currentKey.flags & LLKHF_EXTENDED) != 0,
                keyUp: false));
        if (sent > 0)
        {
            _replayedEnableKeyDown = true;
        }

        return sent == 2;
    }

    private bool TryReplaySuppressedEnableKeyPress()
    {
        if (!_enableKeyDownSuppressed || _replayedEnableKeyDown)
        {
            return false;
        }

        uint sent = SendShortcutInputs(
            CreateKeyboardInput(
                _suppressedEnableVirtualKey,
                _suppressedEnableScanCode,
                _suppressedEnableExtended,
                keyUp: false),
            CreateKeyboardInput(
                _suppressedEnableVirtualKey,
                _suppressedEnableScanCode,
                _suppressedEnableExtended,
                keyUp: true));
        _replayedEnableKeyDown = sent == 1;
        return sent == 2;
    }

    private static INPUT CreateKeyboardInput(int virtualKey, int scanCode, bool extended, bool keyUp)
    {
        uint flags = extended ? KEYEVENTF_EXTENDEDKEY : 0;
        if (keyUp)
        {
            flags |= KEYEVENTF_KEYUP;
        }

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            data = new INPUTUNION
            {
                keyboard = new KEYBDINPUT
                {
                    wVk = (ushort)virtualKey,
                    wScan = (ushort)scanCode,
                    dwFlags = flags,
                    dwExtraInfo = ShortcutReplayExtraInfo
                }
            }
        };
    }

    private uint SendShortcutInputs(params INPUT[] inputs)
    {
        uint sent = _shortcutInputSender != null
            ? _shortcutInputSender(inputs)
            : SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent == inputs.Length)
        {
            return sent;
        }

        ErrorLog.WriteThrottled(
            "ShortcutSuppression.SendInput",
            new Win32Exception(Marshal.GetLastWin32Error(), "Could not replay a non-QuickZoom input."));
        return sent;
    }

    private static bool IsQuickZoomForeground()
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        return GetWindowThreadProcessId(foreground, out uint processId) != 0 &&
               processId == Environment.ProcessId;
    }

    private bool IsInvertKeyMatch(int vk)
    {
        return vk == (int)_invertKey;
    }

    private bool IsFollowCursorKeyMatch(int vk)
    {
        return vk == (int)_followCursorKey;
    }

    internal static Keys SideButtonFromData(int data) => (data >> 16) switch
    {
        1 => Keys.XButton1,
        2 => Keys.XButton2,
        _ => Keys.None
    };

    private bool HandleSideButton(Keys button, bool down)
    {
        if (button == Keys.None) return false;
        if (down) _expiredActivationUps.Remove((int)button);
        if (!down)
        {
            if (_expiredActivationUps.Remove((int)button)) return true;
            if (_heldActivationButton != button) return _suppressedShortcutKeyUps.Remove((int)button);

            // Delay Back/Forward until release so a zoom gesture never navigates.
            bool used = _activationButtonUsed;
            ResetMouseActivation();
            if (used) return true;
            uint id = button == Keys.XButton1 ? 1u : 2u;
            // If only the down event was sent, let the physical up balance it.
            return SendShortcutInputs(MouseInput(MOUSEEVENTF_XDOWN, id), MouseInput(MOUSEEVENTF_XUP, id)) != 1;
        }

        if (_heldActivationButton == button || _suppressedShortcutKeyUps.Contains((int)button)) return true;
        if (_captureSideButton?.Invoke(button) == true)
        {
            _suppressedShortcutKeyUps.Add((int)button);
            return true;
        }

        if (button == _enableKey)
        {
            _heldActivationButton = button;
            _activationButtonUsed = false;
            BeginActivation();
            return true;
        }

        if (!_enableKeyPressed || !MouseShortcutsAllowed()) return false;
        bool invert = _invertEnabled && button == _invertKey;
        if (!invert && button != _followCursorKey) return false;
        _suppressedShortcutKeyUps.Add((int)button);
        MarkEnableKeyUsedByQuickZoom();
        if (invert) QueueMagnifierUpdate(invert: true);
        else SetFollowCursor(!_followCursor);
        return true;
    }

    private void ResetMouseActivation()
    {
        if (_heldActivationButton == Keys.None) return;
        _heldActivationButton = Keys.None;
        _activationButtonUsed = false;
        _enableKeyPressed = false;
        _wheelDeltaRemainder = 0;
    }

    private static INPUT MouseInput(uint flags, uint id) => new()
    {
        data = new INPUTUNION
        {
            mouse = new MOUSEINPUT { dwFlags = flags, mouseData = id, dwExtraInfo = ShortcutReplayExtraInfo }
        }
    };

    private bool TryHandleZoomModeMouseChord(int message)
    {
        bool leftEvent = message is WM_LBUTTONDOWN or WM_LBUTTONUP;
        bool rightEvent = message is WM_RBUTTONDOWN or WM_RBUTTONUP;
        if (!leftEvent && !rightEvent)
        {
            return false;
        }

        // A new press supersedes an orphaned release from a prior gesture.
        if (message == WM_LBUTTONDOWN)
        {
            _suppressLeftMouseButtonUp = false;
            _leftMouseButtonPressed = true;
        }
        else if (message == WM_LBUTTONUP)
        {
            _leftMouseButtonPressed = false;
        }
        else if (message == WM_RBUTTONDOWN)
        {
            _suppressRightMouseButtonUp = false;
            _rightMouseButtonPressed = true;
        }
        else
        {
            _rightMouseButtonPressed = false;
        }

        bool suppress = false;
        if (_enableKeyPressed && (_heldActivationButton != Keys.None || _pressedEnableKeys.Count != 0) &&
            MouseShortcutsAllowed())
        {
            if (message == WM_LBUTTONDOWN)
            {
                _suppressLeftMouseButtonUp = true;
                suppress = true;
            }
            else if (message == WM_RBUTTONDOWN)
            {
                _suppressRightMouseButtonUp = true;
                suppress = true;
            }

            if (_leftMouseButtonPressed &&
                _rightMouseButtonPressed &&
                !_zoomModeMouseChordTriggered)
            {
                _zoomModeMouseChordTriggered = true;
                MarkEnableKeyUsedByQuickZoom();
                QueueZoomModeCycle();
                suppress = true;
            }
        }

        if (message == WM_LBUTTONUP && _suppressLeftMouseButtonUp)
        {
            _suppressLeftMouseButtonUp = false;
            suppress = true;
        }
        else if (message == WM_RBUTTONUP && _suppressRightMouseButtonUp)
        {
            _suppressRightMouseButtonUp = false;
            suppress = true;
        }

        if (!_leftMouseButtonPressed && !_rightMouseButtonPressed)
        {
            _zoomModeMouseChordTriggered = false;
        }

        return suppress;
    }

    private void QueueZoomModeCycle()
    {
        // Count distinct presses even when several arrive before the dispatcher runs.
        _pendingZoomMode = (_pendingZoomMode ?? _zoomMode) switch
        {
            ZoomMode.Fullscreen => ZoomMode.Docked,
            ZoomMode.Docked => ZoomMode.Lens,
            _ => ZoomMode.Fullscreen
        };
        QueueMagnifierUpdate();
    }

    private void ClearPendingMagnifierUpdate()
    {
        _pendingZoomPercent = null;
        _pendingZoomMode = null;
        _pendingInvertToggle = false;
    }

    // Hooks and the dispatcher share a thread. Always post, even on that thread:
    // magnifier startup, teardown and cursor restoration must run after the hook returns.
    private void QueueMagnifierUpdate(int detents = 0, bool invert = false)
    {
        if (detents != 0)
        {
            int start = _pendingZoomPercent ?? (_animTimer?.Enabled == true ? _animTargetPercent : _zoomPercent);
            _pendingZoomPercent = Math.Clamp(start + detents * _stepPercent, MinPercent, _maxPercent);
        }
        _pendingInvertToggle ^= invert;
        if (_magnifierUpdatePosted || _runtimeStopped ||
            (!_pendingZoomPercent.HasValue && !_pendingZoomMode.HasValue && !_pendingInvertToggle))
            return;

        _magnifierUpdatePosted = true;
        try { _uiInvoker.BeginInvoke((MethodInvoker)ApplyPendingMagnifierUpdate); }
        catch
        {
            _magnifierUpdatePosted = false;
            ClearPendingMagnifierUpdate();
            throw;
        }
    }

    private void ApplyPendingMagnifierUpdate()
    {
        int? target = _enabled ? _pendingZoomPercent : null;
        ZoomMode? mode = _pendingZoomMode;
        bool invert = _invertEnabled && _pendingInvertToggle;
        ClearPendingMagnifierUpdate();
        try
        {
            if (_runtimeStopped) return;
            if (invert) _invertColors = !_invertColors;
            if (mode.HasValue && mode.Value != _zoomMode)
            {
                SetZoomModeFromTray(mode.Value, target);
                return;
            }
            if (!target.HasValue && !invert) return;
            ResetExitConfirmation();
            if (target.HasValue) ApplyZoomTarget(target.Value, invert);
            else ApplyTransformCurrentPoint();

            if (invert)
            {
                SaveSettings();
                RefreshMenuAndTrayUi();
            }
        }
        catch (Exception ex) { ErrorLog.WriteThrottled("Magnification.Shortcut", ex); }
        finally
        {
            // Native calls can pump messages. Drain any new input in a later pass.
            _magnifierUpdatePosted = false;
            QueueMagnifierUpdate();
        }
    }

    private void ApplyZoomTarget(int newTarget, bool effectChanged)
    {
        newTarget = Math.Min(newTarget, _maxPercent);
        if (_smoothZoom && AccessibilityPreferences.AnimationsEnabled && newTarget != _zoomPercent)
        {
            bool starting = _zoomPercent <= 100 && newTarget > 100;
            if (starting) _zoomPercent = 101;
            if (starting || effectChanged) ApplyTransformCurrentPoint();

            if (GetCursorPos(out var animPt))
            {
                _animAnchorPoint = animPt;
                _animAnchorValid = true;
            }

            _animStartPercent = _zoomPercent;
            _animTargetPercent = newTarget;
            _animElapsedMs = 0;

            if (!_animTimer.Enabled)
            {
                _animTimer.Start();
            }
        }
        else
        {
            _animTimer?.Stop();
            _animAnchorValid = false;
            _zoomPercent = newTarget;
            _animTargetPercent = _zoomPercent;
            ApplyTransformCurrentPoint();
        }

        if (GetCursorPos(out var pt))
        {
            _staticCenter = pt;
        }
    }
}
