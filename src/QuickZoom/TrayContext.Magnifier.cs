using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace QuickZoom;

internal sealed partial class TrayContext
{
    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagInitialize();

    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagUninitialize();

    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagSetWindowSource(IntPtr hwnd, RECT rect);

    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagSetFullscreenTransform(float magLevel, int xOffset, int yOffset);

    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagSetInputTransform(bool enabled, in RECT source, in RECT destination);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token,
        int informationClass, out int value, int length, out int returned);

    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagSetFullscreenColorEffect([In] ref MAGCOLOREFFECT pEffect);

    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagSetWindowTransform(IntPtr hwnd, [In] ref MAGTRANSFORM pTransform);

    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagSetColorEffect(IntPtr hwnd, [In] ref MAGCOLOREFFECT pEffect);

    [DllImport("Magnification.dll", ExactSpelling = true)]
    private static extern bool MagSetWindowFilterList(IntPtr hwnd, int dwFilterMode, int count, IntPtr[] pHWND);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle,
        string lpClassName,
        string? lpWindowName,
        int dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int nWidth, int nHeight, bool bRepaint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    private const uint SPI_SETCURSORS = 0x0057;
    private const uint LWA_ALPHA = 0x00000002;
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_DISABLED = 0x08000000;
    private const int MS_SHOWMAGNIFIEDCURSOR = 0x0001;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int ENUM_CURRENT_SETTINGS = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private const int MW_FILTERMODE_EXCLUDE = 0;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 0x0003;
    private const int HTTRANSPARENT = -1;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MAGTRANSFORM
    {
        public float v00; public float v01; public float v02;
        public float v10; public float v11; public float v12;
        public float v20; public float v21; public float v22;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MAGCOLOREFFECT
    {
        public float v00; public float v01; public float v02; public float v03; public float v04;
        public float v10; public float v11; public float v12; public float v13; public float v14;
        public float v20; public float v21; public float v22; public float v23; public float v24;
        public float v30; public float v31; public float v32; public float v33; public float v34;
        public float v40; public float v41; public float v42; public float v43; public float v44;
    }

    private static readonly MAGCOLOREFFECT IdentityColorEffect = new()
    {
        v00 = 1f,
        v11 = 1f,
        v22 = 1f,
        v33 = 1f,
        v44 = 1f
    };

    private static readonly MAGCOLOREFFECT InvertColorEffect = new()
    {
        v00 = -1f,
        v11 = -1f,
        v22 = -1f,
        v33 = 1f,
        v40 = 1f,
        v41 = 1f,
        v42 = 1f,
        v44 = 1f
    };

    private sealed class MonitorMagnifierHostForm : Form
    {
        public MonitorMagnifierHostForm(Rectangle bounds)
        {
            Bounds = bounds;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Black;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED;
                cp.Style |= WS_CLIPCHILDREN;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                m.Result = (IntPtr)HTTRANSPARENT;
                return;
            }
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)MA_NOACTIVATE;
                return;
            }

            base.WndProc(ref m);
        }
    }

    private delegate bool WindowColorEffectSetter(IntPtr handle, ref MAGCOLOREFFECT effect);
    private delegate bool WindowTransformSetter(IntPtr handle, ref MAGTRANSFORM transform);

    private sealed class MagnifierWindowApi
    {
        public WindowColorEffectSetter SetColorEffect = MagSetColorEffect;
        public WindowTransformSetter SetTransform = MagSetWindowTransform;
        public Func<IntPtr, RECT, bool> SetSource = MagSetWindowSource;
        public Func<IntPtr, int, int, IntPtr[], bool> SetFilterList = MagSetWindowFilterList;
        public Func<IntPtr, int, int, int, int, bool, bool> Move = MoveWindow;
        public Func<IntPtr, bool> Destroy = DestroyWindow;
    }

    private Func<bool> _initializeMagnification = MagInitialize;
    private Func<bool> _uninitializeMagnification = MagUninitialize;
    private Func<float, int, int, bool> _setFullscreenTransform = MagSetFullscreenTransform;
    private Func<bool, bool> _setFullscreenColorEffect = invert =>
    {
        var effect = invert ? InvertColorEffect : IdentityColorEffect;
        return MagSetFullscreenColorEffect(ref effect);
    };
    private bool _magnifierResetPending;
    private bool _inputTransformApplied;
    private bool? _hasUiAccess;
    private bool _mouseOnlyConfirmed;
    private bool _confirmingInput;
    private Func<bool, RECT, RECT, bool> _setInputTransform =
        static (enabled, source, destination) => MagSetInputTransform(enabled, source, destination);
    private Action _previewMagnification = static () => { };

    // This reads the existing token only. Running as administrator does not
    // grant UIAccess, and the portable build cannot assume input redirection.
    private static bool HasUiAccess()
    {
        const int TokenUIAccess = 26;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent(
            System.Security.Principal.TokenAccessLevels.Query);
        return GetTokenInformation(identity.AccessToken, TokenUIAccess, out int value, sizeof(int), out _) && value != 0;
    }

    private bool ConfirmPointerOnlyZoom()
    {
        const int Digitizer = 94;
        const int TouchOrPen = 0x0f;
        if (_mouseOnlyConfirmed || (GetSystemMetrics(Digitizer) & TouchOrPen) == 0) return true;
        if (_zoomMode == ZoomMode.Fullscreen && ShouldUseFullscreenBackend() && (_hasUiAccess ??= HasUiAccess()))
            return true;
        if (_confirmingInput) return false;
        _confirmingInput = true;
        try
        {
            ResetShortcutState();
            _mouseOnlyConfirmed = MessageBox.Show(L("Error.PointerOnly"), L("Common.AppName"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            return _mouseOnlyConfirmed && !_runtimeStopped;
        }
        finally { _confirmingInput = false; }
    }

    private bool ResetInputTransform()
    {
        if (!_inputTransformApplied) return true;
        if (!RetryMagnifierCleanup("Magnification.ResetInput", () => _setInputTransform(false, default, default)))
            return false;
        _inputTransformApplied = false;
        return true;
    }

    private bool MapFullscreenInput(Rectangle desktop, float mag, int x, int y)
    {
        if (mag <= 1f) return ResetInputTransform();
        if (!(_hasUiAccess ??= !_screenshotMode && HasUiAccess())) return true;
        RECT destination = new() { left = desktop.Left, top = desktop.Top, right = desktop.Right, bottom = desktop.Bottom };
        RECT source = new()
        {
            left = x + (int)Math.Floor(desktop.Left / (double)mag),
            top = y + (int)Math.Floor(desktop.Top / (double)mag),
            right = x + (int)Math.Ceiling(desktop.Right / (double)mag),
            bottom = y + (int)Math.Ceiling(desktop.Bottom / (double)mag)
        };
        if (!_setInputTransform(true, source, destination)) return false;
        _inputTransformApplied = true;
        return true;
    }

    private static IntPtr CreateMagnifierChild(Form host, Rectangle bounds, bool showMagnifiedCursor)
    {
        host.Bounds = bounds;
        if (!SetLayeredWindowAttributes(host.Handle, 0, 255, LWA_ALPHA))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to make the magnifier transparent.");

        int style = WS_CHILD | WS_VISIBLE | WS_DISABLED;
        if (showMagnifiedCursor) style |= MS_SHOWMAGNIFIEDCURSOR;
        IntPtr child = CreateWindowEx(WS_EX_TRANSPARENT, "Magnifier", null, style, 0, 0,
            bounds.Width, bounds.Height, host.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (child == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create magnifier child window.");
        return child;
    }

    private static void ResizeMagnifier(MagnifierWindowApi native, IntPtr child, Size size)
    {
        if (!native.Move(child, 0, 0, size.Width, size.Height, true))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to resize magnifier child window.");
    }

    private static void DisposeMagnifierHost(Form host, ref IntPtr child, MagnifierWindowApi native)
    {
        try
        {
            host.Hide();
            if (child != IntPtr.Zero && !native.Destroy(child))
                ErrorLog.WriteThrottled("Magnification.DestroyWindow", new Win32Exception(Marshal.GetLastWin32Error()));
        }
        finally
        {
            // Destroying the parent also releases any remaining child HWND.
            child = IntPtr.Zero;
            host.Dispose();
        }
    }

    private sealed class MonitorMagnifierWindow : IDisposable
    {
        private readonly MagnifierWindowApi _native = new();
        private readonly MonitorMagnifierHostForm _host;
        private IntPtr _magnifierHandle;
        private bool _hasLastFrame;
        private RECT _lastSourceRect;
        private float _lastMagnification;
        private bool _lastInvertColors;

        public IntPtr HostHandle => _host.Handle;
        public IntPtr MagnifierHandle => _magnifierHandle;

        public MonitorMagnifierWindow(Rectangle bounds, bool showMagnifiedCursor)
        {
            _host = new MonitorMagnifierHostForm(bounds);
            try
            {
                _magnifierHandle = CreateMagnifierChild(_host, bounds, showMagnifiedCursor);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void UpdateBounds(Rectangle bounds)
        {
            _hasLastFrame = false;
            if (_host.Bounds == bounds) return;
            _host.Bounds = bounds;
            ResizeMagnifier(_native, _magnifierHandle, bounds.Size);
        }

        public bool Apply(float magnification, RECT sourceRect, bool invertColors)
        {
            if (_magnifierHandle == IntPtr.Zero)
            {
                return false;
            }

            if (_hasLastFrame &&
                Math.Abs(_lastMagnification - magnification) < 0.0001f &&
                RectEquals(_lastSourceRect, sourceRect) &&
                _lastInvertColors == invertColors)
            {
                return true;
            }

            if (!_hasLastFrame || _lastInvertColors != invertColors)
            {
                MAGCOLOREFFECT colorEffect = invertColors ? InvertColorEffect : IdentityColorEffect;
                if (!_native.SetColorEffect(_magnifierHandle, ref colorEffect))
                {
                    ErrorLog.WriteThrottled("Magnification.SetColorEffect", "MagSetColorEffect failed.");
                    return false;
                }
            }

            if (!_hasLastFrame || Math.Abs(_lastMagnification - magnification) >= 0.0001f)
            {
                var transform = new MAGTRANSFORM
                {
                    v00 = magnification,
                    v11 = magnification,
                    v22 = 1f
                };
                if (!_native.SetTransform(_magnifierHandle, ref transform))
                {
                    ErrorLog.WriteThrottled("Magnification.SetWindowTransform", "MagSetWindowTransform failed.");
                    return false;
                }
            }

            if (!_hasLastFrame || !RectEquals(_lastSourceRect, sourceRect))
            {
                if (!_native.SetSource(_magnifierHandle, sourceRect))
                {
                    ErrorLog.WriteThrottled("Magnification.SetWindowSource", "MagSetWindowSource failed.");
                    return false;
                }
            }

            _lastMagnification = magnification;
            _lastSourceRect = sourceRect;
            _lastInvertColors = invertColors;
            _hasLastFrame = true;
            return true;
        }

        public bool ExcludeFromSource(IntPtr[] handles)
        {
            if (_magnifierHandle != IntPtr.Zero &&
                _native.SetFilterList(_magnifierHandle, MW_FILTERMODE_EXCLUDE, handles.Length, handles))
            {
                return true;
            }

            ErrorLog.WriteThrottled("Magnification.FilterList", "MagSetWindowFilterList failed.");
            return false;
        }

        public void SetVisible(bool visible)
        {
            if (visible)
            {
                if (!_hasLastFrame) return;
                if (!_host.Visible)
                {
                    _host.Show();
                }
            }
            else
            {
                _hasLastFrame = false;
                if (_host.Visible) _host.Hide();
            }
        }

        public void Dispose() => DisposeMagnifierHost(_host, ref _magnifierHandle, _native);
    }

    private sealed class OverlayMagnifierHostForm : Form
    {
        public OverlayMagnifierHostForm(Rectangle bounds)
        {
            Bounds = bounds;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Black;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED;
                cp.Style |= WS_CLIPCHILDREN;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                m.Result = (IntPtr)HTTRANSPARENT;
                return;
            }

            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)MA_NOACTIVATE;
                return;
            }

            base.WndProc(ref m);
        }
    }

    private sealed class OverlayMagnifierWindow : IDisposable
    {
        private readonly MagnifierWindowApi _native = new();
        private readonly OverlayMagnifierHostForm _host;
        private IntPtr _magnifierHandle;
        private bool _hasLastFrame;
        private RECT _lastSourceRect;
        private Rectangle _lastBounds;
        private Size _lastSize;
        private LensShape _lastShape = (LensShape)(-1);
        private float _lastMagnification;
        private MAGCOLOREFFECT _lastColorEffect;

        public IntPtr HostHandle => _host.Handle;
        public IntPtr MagnifierHandle => _magnifierHandle;
        public bool ShowMagnifiedCursor { get; }

        public OverlayMagnifierWindow(Rectangle bounds, bool showMagnifiedCursor, LensShape shape)
        {
            ShowMagnifiedCursor = showMagnifiedCursor;
            _host = new OverlayMagnifierHostForm(bounds);
            try
            {
                _magnifierHandle = CreateMagnifierChild(_host, bounds, showMagnifiedCursor);
                ApplyShape(shape);
                _lastBounds = bounds;
                _lastSize = bounds.Size;
                _lastShape = shape;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void UpdateBounds(Rectangle bounds, LensShape shape)
        {
            bool sizeChanged = _lastSize != bounds.Size;
            bool shapeChanged = _lastShape != shape;
            if (_lastBounds == bounds && !shapeChanged) return;

            _host.Bounds = bounds;
            if (sizeChanged) ResizeMagnifier(_native, _magnifierHandle, bounds.Size);
            if (sizeChanged || shapeChanged)
            {
                ApplyShape(shape);
                _hasLastFrame = false;
            }

            _lastBounds = bounds;
            _lastSize = bounds.Size;
            _lastShape = shape;
        }

        public bool Apply(float magnification, RECT sourceRect, MAGCOLOREFFECT colorEffect)
        {
            if (_magnifierHandle == IntPtr.Zero)
            {
                return false;
            }

            bool colorEffectChanged = !_hasLastFrame || !ColorEffectEquals(_lastColorEffect, colorEffect);
            if (_hasLastFrame &&
                Math.Abs(_lastMagnification - magnification) < 0.0001f &&
                RectEquals(_lastSourceRect, sourceRect) &&
                !colorEffectChanged)
            {
                return true;
            }

            if (colorEffectChanged)
            {
                if (!_native.SetColorEffect(_magnifierHandle, ref colorEffect))
                {
                    ErrorLog.WriteThrottled("OverlayMagnification.SetColorEffect", "MagSetColorEffect failed.");
                    return false;
                }
            }

            if (!_hasLastFrame || Math.Abs(_lastMagnification - magnification) >= 0.0001f)
            {
                var transform = new MAGTRANSFORM
                {
                    v00 = magnification,
                    v11 = magnification,
                    v22 = 1f
                };
                if (!_native.SetTransform(_magnifierHandle, ref transform))
                {
                    ErrorLog.WriteThrottled("OverlayMagnification.SetWindowTransform", "MagSetWindowTransform failed.");
                    return false;
                }
            }

            if (colorEffectChanged || !RectEquals(_lastSourceRect, sourceRect))
            {
                if (!_native.SetSource(_magnifierHandle, sourceRect))
                {
                    ErrorLog.WriteThrottled("OverlayMagnification.SetWindowSource", "MagSetWindowSource failed.");
                    return false;
                }
            }

            _lastMagnification = magnification;
            _lastSourceRect = sourceRect;
            _lastColorEffect = colorEffect;
            _hasLastFrame = true;
            return true;
        }

        public bool ExcludeFromSource()
        {
            if (_magnifierHandle == IntPtr.Zero)
            {
                return false;
            }

            IntPtr[] handles = [HostHandle];
            if (!_native.SetFilterList(_magnifierHandle, MW_FILTERMODE_EXCLUDE, handles.Length, handles))
            {
                ErrorLog.WriteThrottled("OverlayMagnification.FilterList", "MagSetWindowFilterList failed.");
                return false;
            }

            return true;
        }

        public void SetVisible(bool visible)
        {
            if (visible)
            {
                if (!_hasLastFrame) return;
                if (!_host.Visible)
                {
                    _host.Show();
                }
            }
            else if (_host.Visible)
            {
                _host.Hide();
            }
        }

        private void ApplyShape(LensShape shape)
        {
            _host.Region?.Dispose();
            _host.Region = null;

            if (shape == LensShape.Rectangle || shape == LensShape.Square)
            {
                return;
            }

            using GraphicsPath path = new();
            Rectangle rect = new(Point.Empty, _host.Size);
            if (shape == LensShape.Circle)
            {
                path.AddEllipse(rect);
            }

            _host.Region = new Region(path);
        }

        public void Dispose() => DisposeMagnifierHost(_host, ref _magnifierHandle, _native);
    }

    private static bool RectEquals(RECT a, RECT b)
    {
        return a.left == b.left &&
            a.top == b.top &&
            a.right == b.right &&
            a.bottom == b.bottom;
    }

    private static bool ColorEffectEquals(MAGCOLOREFFECT a, MAGCOLOREFFECT b)
    {
        return Math.Abs(a.v00 - b.v00) < 0.0001f &&
            Math.Abs(a.v11 - b.v11) < 0.0001f &&
            Math.Abs(a.v22 - b.v22) < 0.0001f &&
            Math.Abs(a.v33 - b.v33) < 0.0001f &&
            Math.Abs(a.v40 - b.v40) < 0.0001f &&
            Math.Abs(a.v41 - b.v41) < 0.0001f &&
            Math.Abs(a.v42 - b.v42) < 0.0001f &&
            Math.Abs(a.v44 - b.v44) < 0.0001f;
    }

    private void ResetFullscreenFrameCache()
    {
        _lastFullscreenMagnification = float.NaN;
        _lastFullscreenXOffset = int.MinValue;
        _lastFullscreenYOffset = int.MinValue;
        _lastFullscreenInvertColors = null;
    }

    private bool IsPerMonitorTrackingSuspended => _suspendPerMonitorTrackingForMenu || _suspendPerMonitorTrackingForShellUi;

    private void SetPerMonitorWindowsVisible(bool visible)
    {
        foreach (MonitorMagnifierWindow window in _monitorWindows.Values)
        {
            window.SetVisible(visible);
        }
    }

    private void UpdateShellUiTrackingState()
    {
        if (_useFullscreenBackend || !_magActive)
        {
            _suspendPerMonitorTrackingForShellUi = false;
            return;
        }

        long now = Environment.TickCount64;
        if (now - _lastShellUiTrackingCheckTick < 100)
        {
            return;
        }

        _lastShellUiTrackingCheckTick = now;

        bool shouldSuspend = IsShellPopupForeground();
        if (shouldSuspend == _suspendPerMonitorTrackingForShellUi)
        {
            return;
        }

        _suspendPerMonitorTrackingForShellUi = shouldSuspend;
        if (shouldSuspend) SetPerMonitorWindowsVisible(false);
        UpdateFollowTimerState();
    }

    private static bool IsShellPopupForeground()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var className = new StringBuilder(256);
        if (GetClassName(hwnd, className, className.Capacity) <= 0)
        {
            return false;
        }

        string cls = className.ToString();
        return string.Equals(cls, "#32768", StringComparison.Ordinal) ||
            string.Equals(cls, "Shell_TrayWnd", StringComparison.Ordinal) ||
            string.Equals(cls, "NotifyIconOverflowWindow", StringComparison.Ordinal) ||
            string.Equals(cls, "TopLevelWindowForOverflowXamlIsland", StringComparison.Ordinal) ||
            string.Equals(cls, "Xaml_WindowedPopupClass", StringComparison.Ordinal);
    }

    // Keep ownership until both system effects are neutral and teardown succeeds.
    private static bool RetryMagnifierCleanup(string operation, Func<bool> cleanup)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (cleanup()) return true;
            }
            catch (Exception ex)
            {
                ErrorLog.WriteThrottled(operation, ex);
            }
        }

        ErrorLog.WriteThrottled(operation, "Native cleanup failed.");
        return false;
    }

    private bool TryResetFullscreen()
    {
        bool input = ResetInputTransform();
        if (!_useFullscreenBackend) return input;
        bool geometry = RetryMagnifierCleanup("Magnification.ResetTransform", () => _setFullscreenTransform(1f, 0, 0));
        bool color = RetryMagnifierCleanup("Magnification.ResetColor", () => _setFullscreenColorEffect(false));
        ResetFullscreenFrameCache();
        if (!input || !geometry || !color) return false;
        _useFullscreenBackend = false;
        return true;
    }

    private void ReleaseMagnification()
    {
        _focusTracking?.Clear();
        RunGuarded("Shutdown.Overlay", DestroyOverlayWindow);
        RunGuarded("Shutdown.Monitors", DestroyMonitorWindows);
        _monitorLayoutDirty = true;
        _suspendPerMonitorTrackingForShellUi = false;
        _lockedScreen = null;
        if (!_magActive) return;

        _magnifierResetPending = !TryResetFullscreen() ||
            !RetryMagnifierCleanup("Magnification.Uninitialize", _uninitializeMagnification);
        if (_magnifierResetPending)
        {
            NotifyMagnifierInitializationFailure();
            return;
        }

        _magActive = false;
        ResetFullscreenFrameCache();
    }

    private void EnsureMag(bool active)
    {
        if (!active)
        {
            ReleaseMagnification();
            return;
        }
        if (_runtimeStopped) return;

        try
        {
            if (_magnifierResetPending)
            {
                ReleaseMagnification();
                if (_magnifierResetPending)
                {
                    ClearMagnificationRequest();
                    return;
                }
            }

            if (!_magActive)
            {
                _magActive = _initializeMagnification();
                if (!_magActive)
                {
                    if (!_magInitializationFailureLogged)
                        ErrorLog.Write("Magnification", "MagInitialize failed.");
                    _magInitializationFailureLogged = true;
                    HandleMagnifierFailure();
                    return;
                }

                _magInitializationFailureLogged = false;
                ResetFullscreenFrameCache();
                _monitorLayoutDirty = true;
            }

            bool fullscreen = _zoomMode == ZoomMode.Fullscreen && ShouldUseFullscreenBackend();
            if (!fullscreen && !TryResetFullscreen())
            {
                HandleMagnifierFailure();
                return;
            }

            if (_zoomMode == ZoomMode.Fullscreen) DestroyOverlayWindow();
            if (fullscreen || _zoomMode != ZoomMode.Fullscreen)
            {
                if (_monitorWindows.Count > 0) DestroyMonitorWindows();
                _suspendPerMonitorTrackingForShellUi = false;
            }
            if (_useFullscreenBackend != fullscreen)
            {
                _useFullscreenBackend = fullscreen;
                ResetFullscreenFrameCache();
            }
        }
        catch (Exception ex)
        {
            ErrorLog.WriteThrottled("Magnification.Initialize", ex);
            HandleMagnifierFailure();
        }
    }

    private bool ShouldUseFullscreenBackend()
    {
        // Cursor-based selection is resolved after the current tracking sample.
        int allCount = GetOrderedScreens().Count;
        return allCount == 1 || _displaySelectionMode == DisplaySelectionMode.AllDisplays ||
            !UseCursorMonitorSelection && GetSelectedScreens().Count == allCount;
    }

    private bool MonitorWindowLayoutMatches(List<Screen> selectedScreens)
    {
        if (_monitorWindows.Count != selectedScreens.Count)
        {
            return false;
        }

        foreach (Screen screen in selectedScreens)
        {
            if (!_monitorWindows.ContainsKey(screen.DeviceName))
            {
                return false;
            }
        }

        return true;
    }

    private void SyncMonitorWindows(List<Screen> selectedScreens)
    {
        var selectedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Screen screen in selectedScreens)
        {
            selectedKeys.Add(screen.DeviceName);
            if (!_monitorWindows.TryGetValue(screen.DeviceName, out MonitorMagnifierWindow? window))
            {
                window = new MonitorMagnifierWindow(screen.Bounds, showMagnifiedCursor: true);
                _monitorWindows[screen.DeviceName] = window;
            }
            else
            {
                window.UpdateBounds(screen.Bounds);
            }
        }

        var toRemove = new List<string>();
        foreach (var kvp in _monitorWindows)
        {
            if (!selectedKeys.Contains(kvp.Key))
            {
                kvp.Value.Dispose();
                toRemove.Add(kvp.Key);
            }
        }

        foreach (string key in toRemove)
        {
            _monitorWindows.Remove(key);
            _lastAnchorByMonitor.Remove(key);
        }

        if (!ApplyMagnifierFilterLists())
            throw new InvalidOperationException("Failed to exclude magnifier windows.");
        _monitorLayoutDirty = false;
    }

    private void DestroyMonitorWindows()
    {
        foreach (var window in _monitorWindows.Values)
        {
            RunGuarded("Magnification.DisposeMonitor", window.Dispose);
        }

        _monitorWindows.Clear();
        _lastAnchorByMonitor.Clear();
    }

    private void DestroyOverlayWindow()
    {
        OverlayMagnifierWindow? window = _overlayWindow;
        _overlayWindow = null;
        _smoothedLensCenter = null;
        window?.Dispose();
    }

    private void RefreshMagnifierCursorRendering()
    {
        if (!_magActive || _magnifierResetPending) return;
        if (_zoomMode != ZoomMode.Fullscreen)
        {
            DestroyOverlayWindow();
            ApplyTransformCurrentPoint();
            return;
        }

        if (_useFullscreenBackend || _monitorWindows.Count == 0)
        {
            return;
        }

        DestroyMonitorWindows();
        _monitorLayoutDirty = true;
        ApplyTransformCurrentPoint();
    }

    private bool ApplyMagnifierFilterLists()
    {
        if (_monitorWindows.Count == 0)
        {
            return true;
        }

        var hostHandles = new IntPtr[_monitorWindows.Count];
        int i = 0;
        foreach (MonitorMagnifierWindow window in _monitorWindows.Values)
        {
            hostHandles[i++] = window.HostHandle;
        }

        foreach (MonitorMagnifierWindow window in _monitorWindows.Values)
        {
            if (!window.ExcludeFromSource(hostHandles))
            {
                return false;
            }
        }

        return true;
    }

    private void ClearMagnificationRequest()
    {
        _animTimer?.Stop();
        _zoomPercent = _animStartPercent = _animTargetPercent = MinPercent;
        _animAnchorValid = false;
    }

    private void DisableMagAndReset()
    {
        ClearMagnificationRequest();
        EnsureMag(false);
        UpdateFollowTimerState();
    }

    private void SettleZoomAnimation()
    {
        int target = _animTimer?.Enabled == true ? _animTargetPercent : _zoomPercent;
        _animTimer?.Stop();
        _animAnchorValid = false;
        _zoomPercent = _animStartPercent = _animTargetPercent = Math.Clamp(target, MinPercent, _maxPercent);
    }

    private void ClampZoom()
    {
        SettleZoomAnimation();
        ApplyTransformCurrentPoint();
    }

    private static float PercentToMag(int percent) => Math.Max(1.0f, percent / 100f);

    private void ApplyTransformCurrentPoint()
    {
        if (_confirmingInput || _runtimeStopped) return;
        bool needsVisualEffect = _invertColors || _zoomPercent > MinPercent;
        if (_screenshotMode && needsVisualEffect)
        {
            _previewMagnification();
            return;
        }

        if (!needsVisualEffect)
        {
            if (_autoDisableAt100 || _zoomMode != ZoomMode.Fullscreen || _magnifierResetPending || _screenshotMode)
            {
                DisableMagAndReset();
                return;
            }

            // Retaining the engine at 1x must not retain visible transformed frames.
            SetPerMonitorWindowsVisible(false);
            DestroyOverlayWindow();
            if (!TryResetFullscreen()) HandleMagnifierFailure();
            _suspendPerMonitorTrackingForShellUi = false;
            _lockedScreen = null;
            UpdateFollowTimerState();
            return;
        }

        if (_zoomPercent > MinPercent && !ConfirmPointerOnlyZoom())
        {
            DisableMagAndReset();
            return;
        }
        EnsureMag(true);
        if (_magActive && !_magnifierResetPending && !_runtimeStopped)
            ApplyTransformAtPoint(GetReferencePointForTransform(), PercentToMag(_zoomPercent));
        UpdateFollowTimerState();
    }

    private POINT GetReferencePoint()
    {
        if (_followCursor && GetCursorPos(out var pt))
        {
            return pt;
        }

        if (_staticCenter.X != 0 || _staticCenter.Y != 0)
        {
            return _staticCenter;
        }

        return GetCursorPos(out pt) ? pt : default;
    }

    private POINT GetReferencePointForTransform()
    {
        if (_zoomMode != ZoomMode.Fullscreen)
        {
            return GetCursorPos(out var overlayPoint) ? overlayPoint : default;
        }

        if (_animAnchorValid && _animTimer != null && _animTimer.Enabled && !_useFullscreenBackend)
        {
            return _animAnchorPoint;
        }

        return GetReferencePoint();
    }

    private void ApplyTransformAtPoint(POINT pt, float mag)
    {
        if (!_magActive || _magnifierResetPending || _runtimeStopped)
        {
            return;
        }

        try
        {
            RenderMagnifierFrame(pt, mag);
        }
        catch (Exception ex)
        {
            ErrorLog.WriteThrottled("Magnification.Frame", ex);
            HandleMagnifierFailure();
        }
    }

    private void RenderMagnifierFrame(POINT pt, float mag)
    {
        long frameStartTicks = Stopwatch.GetTimestamp();
        pt = ResolveActivityTracking(pt);

        if (_zoomMode != ZoomMode.Fullscreen)
        {
            ApplyOverlayTransform(pt);
            return;
        }

        var selectedScreens = GetSelectedScreens();
        if (selectedScreens.Count == 0)
        {
            return;
        }

        if (_useFullscreenBackend)
        {
            ApplyFullscreenTransform(pt, mag, selectedScreens);
            return;
        }

        UpdateShellUiTrackingState();

        if (IsPerMonitorTrackingSuspended)
        {
            return;
        }

        if (_monitorLayoutDirty || !MonitorWindowLayoutMatches(selectedScreens))
        {
            SyncMonitorWindows(selectedScreens);
        }

        Point point = new(pt.X, pt.Y);
        Screen? active = ResolveActiveScreen(selectedScreens, point);
        foreach (Screen screen in selectedScreens)
        {
            if (!_monitorWindows.TryGetValue(screen.DeviceName, out MonitorMagnifierWindow? window))
                continue;

            Point anchorPoint = ResolveScreenAnchor(screen, active, point);
            RECT sourceRect = BuildSourceRect(screen.Bounds, anchorPoint, mag);
            if (!window.Apply(mag, sourceRect, _invertColors))
            {
                HandleMagnifierFailure();
                return;
            }
            window.SetVisible(true);
        }

        if (selectedScreens.Count == 1)
        {
            LogSlowSingleMonitorFrame(frameStartTicks, selectedScreens[0]);
        }
    }

    private void LogSlowSingleMonitorFrame(long frameStartTicks, Screen selectedScreen)
    {
        double elapsedMs = (Stopwatch.GetTimestamp() - frameStartTicks) * 1000.0 / Stopwatch.Frequency;
        long now = Environment.TickCount64;
        if (elapsedMs < 9.0 || now - _lastSlowPerMonitorFrameLogTick < 3000)
        {
            return;
        }

        _lastSlowPerMonitorFrameLogTick = now;
        int refreshRate = GetScreenRefreshRate(selectedScreen);
        ErrorLog.Write(
            "PerMonitorPerf",
            $"Single-monitor frame took {elapsedMs:F2} ms on {GetFriendlyScreenLabel(selectedScreen, TryGetDisplayNumber(selectedScreen.DeviceName) ?? 1)} ({selectedScreen.DeviceName}), refresh={refreshRate}Hz, targetFps={GetEffectiveRenderingFps()}.");
    }

    private void ApplyOverlayTransform(POINT fallbackPoint)
    {
        Point anchor = new(fallbackPoint.X, fallbackPoint.Y);
        Screen screen = Screen.FromPoint(anchor);
        Size overlaySize = _zoomMode == ZoomMode.Docked ? BuildDockBounds(screen.Bounds, anchor).Size
            : GetLensDimensions(screen.Bounds);
        float mag = PercentToMag(_zoomPercent);
        anchor = TrackOverlayAnchor(anchor, screen.Bounds, new Size(
            Math.Max(1, (int)(overlaySize.Width / mag)), Math.Max(1, (int)(overlaySize.Height / mag))));
        Rectangle bounds = _zoomMode == ZoomMode.Docked
            ? BuildDockBounds(screen.Bounds, anchor)
            : BuildLensBounds(anchor, screen.Bounds);

        // A live pointer lens is click-through. Position the source so that the
        // desktop pixel under the pointer also appears there in the lens, even
        // where the viewport was clamped against an edge. A dock or frozen
        // keyboard view is a preview and uses independent centered framing.
        RECT sourceRect = _zoomMode == ZoomMode.Lens && !_tracking.KeyboardActive
            ? BuildLensSourceRect(screen.Bounds, anchor, bounds, mag)
            : BuildOverlaySourceRect(screen.Bounds, anchor, bounds.Size, mag);
        MAGCOLOREFFECT colorEffect = _invertColors ? InvertColorEffect : IdentityColorEffect;
        LensShape shape = _zoomMode == ZoomMode.Docked ? LensShape.Rectangle : _lensShape;

        try
        {
            bool showMagnifiedCursor = _zoomMode == ZoomMode.Lens && (!_followCursor || _tracking.KeyboardActive);
            if (_overlayWindow != null && _overlayWindow.ShowMagnifiedCursor != showMagnifiedCursor)
                DestroyOverlayWindow();
            if (_overlayWindow == null)
            {
                KeepTrayPopupOpenForOverlayActivation();
            }

            if (_overlayWindow == null)
            {
                _overlayWindow = new OverlayMagnifierWindow(bounds, showMagnifiedCursor, shape);
                if (!_overlayWindow.ExcludeFromSource())
                {
                    HandleMagnifierFailure();
                    return;
                }
            }

            _overlayWindow.UpdateBounds(bounds, shape);
            if (!_overlayWindow.Apply(mag, sourceRect, colorEffect))
            {
                HandleMagnifierFailure();
                return;
            }
            _overlayWindow.SetVisible(true);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("OverlayMagnification", ex);
            HandleMagnifierFailure();
        }
    }

    private void HandleMagnifierFailure()
    {
        _invertColors = false;
        ClearPendingMagnifierUpdate();
        DisableMagAndReset();
        NotifyMagnifierInitializationFailure();
    }

    private bool _magnifierFailureNotificationPending;

    private void NotifyMagnifierInitializationFailure()
    {
        if (_runtimeStopped || _magnifierFailureNotificationPending)
        {
            return;
        }

        _magnifierFailureNotificationPending = true;
        try
        {
            // Magnifier creation can originate inside a low-level input hook.
            // Return from the hook before waiting for the user to dismiss a dialog.
            _uiInvoker.BeginInvoke((MethodInvoker)(() =>
            {
                try
                {
                    if (!_runtimeStopped)
                    {
                        MessageBox.Show(L("Error.MagnifierInit"), L("Common.AppName"),
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
                catch (Exception ex)
                {
                    ErrorLog.WriteThrottled("Magnification.FailureNotification", ex);
                }
                finally
                {
                    _magnifierFailureNotificationPending = false;
                }
            }));
        }
        catch (Exception ex)
        {
            _magnifierFailureNotificationPending = false;
            ErrorLog.WriteThrottled("Magnification.FailureNotification", ex);
        }
    }

    private Rectangle BuildLensBounds(Point anchor, Rectangle screenBounds)
    {
        PointF target = new(anchor.X, anchor.Y);
        PointF center = _tracking.KeyboardActive && _smoothedLensCenter.HasValue &&
            AccessibilityPreferences.AnimationsEnabled
            ? new PointF(
                (_smoothedLensCenter.Value.X * 0.68f) + (target.X * 0.32f),
                (_smoothedLensCenter.Value.Y * 0.68f) + (target.Y * 0.32f))
            : target;
        _smoothedLensCenter = center;

        Size size = GetLensDimensions(screenBounds);
        int width = size.Width;
        int height = size.Height;
        int x = (int)Math.Round(center.X - (width / 2.0));
        int y = (int)Math.Round(center.Y - (height / 2.0));

        x = Math.Clamp(x, screenBounds.Left, Math.Max(screenBounds.Left, screenBounds.Right - width));
        y = Math.Clamp(y, screenBounds.Top, Math.Max(screenBounds.Top, screenBounds.Bottom - height));
        return new Rectangle(x, y, width, height);
    }

    private Size GetLensDimensions(Rectangle screenBounds)
    {
        int maxWidth = _lensShape == LensShape.Rectangle
            ? screenBounds.Width : Math.Min(screenBounds.Width, screenBounds.Height);
        int width = Math.Clamp(_lensSize, Math.Min(100, maxWidth), maxWidth);
        int height = _lensShape == LensShape.Rectangle
            ? Math.Clamp((int)Math.Round(width * 9.0 / 16.0), 56, Math.Max(56, screenBounds.Height)) : width;
        return new Size(width, height);
    }

    private Rectangle BuildDockBounds(Rectangle screenBounds, Point anchor)
    {
        DockPosition position = _dockPosition;
        Rectangle preferredBounds = BuildDockBoundsForPosition(screenBounds, position);
        if (preferredBounds.Contains(anchor))
        {
            position = OppositeDockPosition(position);
        }

        return BuildDockBoundsForPosition(screenBounds, position);
    }

    private Rectangle BuildDockBoundsForPosition(Rectangle screenBounds, DockPosition position)
    {
        int sizePercent = Math.Clamp(_dockSizePercent, 10, 50);
        return position switch
        {
            DockPosition.Bottom => new Rectangle(
                screenBounds.Left,
                screenBounds.Bottom - Math.Max(80, (int)Math.Round(screenBounds.Height * sizePercent / 100.0)),
                screenBounds.Width,
                Math.Max(80, (int)Math.Round(screenBounds.Height * sizePercent / 100.0))),
            DockPosition.Left => new Rectangle(
                screenBounds.Left,
                screenBounds.Top,
                Math.Max(120, (int)Math.Round(screenBounds.Width * sizePercent / 100.0)),
                screenBounds.Height),
            DockPosition.Right => new Rectangle(
                screenBounds.Right - Math.Max(120, (int)Math.Round(screenBounds.Width * sizePercent / 100.0)),
                screenBounds.Top,
                Math.Max(120, (int)Math.Round(screenBounds.Width * sizePercent / 100.0)),
                screenBounds.Height),
            _ => new Rectangle(
                screenBounds.Left,
                screenBounds.Top,
                screenBounds.Width,
                Math.Max(80, (int)Math.Round(screenBounds.Height * sizePercent / 100.0)))
        };
    }

    private static DockPosition OppositeDockPosition(DockPosition position) => position switch
    {
        DockPosition.Bottom => DockPosition.Top,
        DockPosition.Left => DockPosition.Right,
        DockPosition.Right => DockPosition.Left,
        _ => DockPosition.Bottom
    };

    private static RECT BuildLensSourceRect(Rectangle screen, Point pointer, Rectangle lens, float mag)
    {
        int width = Math.Clamp(1 + (int)Math.Floor((lens.Width - 1) / (double)mag), 1, screen.Width);
        int height = Math.Clamp(1 + (int)Math.Floor((lens.Height - 1) / (double)mag), 1, screen.Height);
        int left = pointer.X - (int)Math.Floor((pointer.X - lens.Left) / (double)mag);
        int top = pointer.Y - (int)Math.Floor((pointer.Y - lens.Top) / (double)mag);
        left = Math.Clamp(left, screen.Left, screen.Right - width);
        top = Math.Clamp(top, screen.Top, screen.Bottom - height);
        return new RECT { left = left, top = top, right = left + width, bottom = top + height };
    }

    private static RECT BuildOverlaySourceRect(Rectangle sourceBounds, Point anchorPoint, Size viewportSize, float mag)
    {
        int viewW = Math.Max(1, (int)Math.Round(viewportSize.Width / mag));
        int viewH = Math.Max(1, (int)Math.Round(viewportSize.Height / mag));
        int offsetX = (int)Math.Round(anchorPoint.X - (viewW / 2.0));
        int offsetY = (int)Math.Round(anchorPoint.Y - (viewH / 2.0));

        int maxX = sourceBounds.Right - viewW;
        int maxY = sourceBounds.Bottom - viewH;
        offsetX = Math.Clamp(offsetX, sourceBounds.Left, Math.Max(sourceBounds.Left, maxX));
        offsetY = Math.Clamp(offsetY, sourceBounds.Top, Math.Max(sourceBounds.Top, maxY));

        return new RECT
        {
            left = offsetX,
            top = offsetY,
            right = offsetX + viewW,
            bottom = offsetY + viewH
        };
    }

    private Screen? ResolveActiveScreen(List<Screen> screens, Point point)
    {
        Screen? current = null;
        foreach (Screen screen in screens)
        {
            if (!_autoSwitchMonitor && string.Equals(screen.DeviceName, _lockedScreen?.DeviceName, StringComparison.OrdinalIgnoreCase))
                return _lockedScreen = screen;
            if (screen.Bounds.Contains(point)) current = screen;
        }

        if (_autoSwitchMonitor) return current;
        return _lockedScreen = current ?? screens[0];
    }

    private Point ResolveScreenAnchor(Screen screen, Screen? active, Point point)
    {
        if (screen == active && screen.Bounds.Contains(point))
        {
            _lastAnchorByMonitor[screen.DeviceName] = point;
            return point;
        }
        if (_lastAnchorByMonitor.TryGetValue(screen.DeviceName, out Point last) && screen.Bounds.Contains(last))
            return last;
        return new Point(screen.Bounds.Left + screen.Bounds.Width / 2, screen.Bounds.Top + screen.Bounds.Height / 2);
    }

    private void ApplyFullscreenTransform(POINT pt, float mag, List<Screen> selectedScreens)
    {
        // A virtual-desktop midpoint can be in a gap. Use the actual destination
        // display for centering, then express its source relative to the primary.
        Point point = new(pt.X, pt.Y);
        Screen? active = ResolveActiveScreen(selectedScreens, point);
        Screen screen = active ?? selectedScreens[0];
        Point anchor = ResolveScreenAnchor(screen, active, point);
        Rectangle bounds = screen.Bounds;
        RECT rect = BuildSourceRect(bounds, anchor, mag);
        int xOffset = FullscreenOffset(rect.left, bounds.Left, bounds.Right, anchor.X, mag);
        int yOffset = FullscreenOffset(rect.top, bounds.Top, bounds.Bottom, anchor.Y, mag);

        if (_lastFullscreenInvertColors != _invertColors)
        {
            if (!_setFullscreenColorEffect(_invertColors))
            {
                ErrorLog.WriteThrottled("Magnification.FullscreenColorEffect", "MagSetFullscreenColorEffect failed.");
                HandleMagnifierFailure();
                return;
            }
            _lastFullscreenInvertColors = _invertColors;
        }

        if (_lastFullscreenMagnification == mag && _lastFullscreenXOffset == xOffset &&
            _lastFullscreenYOffset == yOffset) return;
        if (!_setFullscreenTransform(mag, xOffset, yOffset) ||
            !MapFullscreenInput(SystemInformation.VirtualScreen, mag, xOffset, yOffset))
        {
            ErrorLog.WriteThrottled("Magnification.FullscreenTransform", "MagSetFullscreenTransform failed.");
            HandleMagnifierFailure();
            return;
        }
        _lastFullscreenMagnification = mag;
        _lastFullscreenXOffset = xOffset;
        _lastFullscreenYOffset = yOffset;
    }

    private static int FullscreenOffset(int source, int first, int end, int anchor, float mag)
    {
        int offset = source - (int)Math.Round(first / (double)mag);
        // Keep the projected point inside the physical display even when a
        // negative origin or a fractional zoom introduces rounding at a seam.
        int min = anchor - (int)Math.Floor((end - 1) / (double)mag);
        int max = anchor - (int)Math.Ceiling(first / (double)mag);
        return max >= min ? Math.Clamp(offset, min, max) : offset;
    }

    private RECT BuildSourceRect(Rectangle bounds, Point anchorPoint, float mag)
    {
        if (!_centerCursor && !_tracking.KeyboardActive)
            return TrackSourceRectangle(bounds, BuildLensSourceRect(bounds, anchorPoint, bounds, mag));

        int viewW = Math.Max(1, (int)Math.Round(bounds.Width / mag));
        int viewH = Math.Max(1, (int)Math.Round(bounds.Height / mag));

        int offsetX;
        int offsetY;

        if (_centerCursor)
        {
            offsetX = (int)Math.Round(anchorPoint.X - (viewW / 2.0));
            offsetY = (int)Math.Round(anchorPoint.Y - (viewH / 2.0));
        }
        else
        {
            int relX = anchorPoint.X - bounds.Left;
            int relY = anchorPoint.Y - bounds.Top;
            offsetX = (int)Math.Round(anchorPoint.X - (relX / mag));
            offsetY = (int)Math.Round(anchorPoint.Y - (relY / mag));
        }

        int minX = bounds.Left;
        int minY = bounds.Top;
        int maxX = bounds.Right - viewW;
        int maxY = bounds.Bottom - viewH;

        if (offsetX < minX) offsetX = minX;
        if (offsetY < minY) offsetY = minY;
        if (offsetX > maxX) offsetX = maxX;
        if (offsetY > maxY) offsetY = maxY;

        return TrackSourceRectangle(bounds, new RECT
        {
            left = offsetX,
            top = offsetY,
            right = offsetX + viewW,
            bottom = offsetY + viewH
        });
    }

    private int GetEffectiveRenderingFps()
    {
        return _fps == UnlimitedFps ? GetUnlimitedRenderingFps() : Math.Clamp(_fps, 60, 240);
    }

    private int GetUnlimitedRenderingFps()
    {
        int refreshRate = 60;
        foreach (Screen screen in Screen.AllScreens)
        {
            refreshRate = Math.Max(refreshRate, GetScreenRefreshRate(screen));
        }

        return refreshRate;
    }

    private int GetScreenRefreshRate(Screen screen)
    {
        try
        {
            var mode = new DEVMODE
            {
                dmSize = (ushort)Marshal.SizeOf<DEVMODE>()
            };

            if (EnumDisplaySettings(screen.DeviceName, ENUM_CURRENT_SETTINGS, ref mode) && mode.dmDisplayFrequency > 0)
            {
                return (int)Math.Clamp(mode.dmDisplayFrequency, 30u, 1000u);
            }
        }
        catch
        {
            // Ignore and fall back.
        }

        return 60;
    }
}
