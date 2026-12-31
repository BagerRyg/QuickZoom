using System.Runtime.InteropServices;

namespace QuickZoom;

internal sealed partial class TrayContext
{
    private static volatile TrayContext? _currentRuntime;
    private static int _reportingFault;

    internal static void HandleProcessFailure(Exception? ex)
    {
        // A terminating worker cannot safely invoke forms or wait for the UI.
        try { _currentRuntime?.TryRestoreBeforeForcedExit(); }
        finally { ErrorLog.WriteCrash("AppDomain", ex); }
    }

    internal static void HandleUiFailure(Exception ex)
    {
        if (Interlocked.Exchange(ref _reportingFault, 1) != 0) return;
        TrayContext? owner = _currentRuntime;
        try
        {
            owner?.StopRuntime();
            ErrorLog.WriteCrash("UI", ex);
            MessageBox.Show(owner?.L("Error.RuntimeStopped") ??
                "QuickZoom stopped after an unexpected error. Reopen QuickZoom to start again.",
                "QuickZoom", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            // Modal setup and repair loops must not resume a failed session.
            Environment.Exit(1);
        }
    }

    private void HandleRuntimeFailure(string source, Exception ex)
    {
        if (_runtimeStopped || _screenshotMode || !ReferenceEquals(_currentRuntime, this))
        {
            ErrorLog.WriteThrottled(source, ex);
            return;
        }
        HandleUiFailure(ex);
    }

    // Register independently of the hook and UI pumps. Only the owning UI
    // thread disposes controls. A stalled owner requires explicit confirmation.
    private sealed class EmergencyExit : IDisposable
    {
        private const uint HotkeyMessage = 0x0312;
        private const uint QuitMessage = 0x0012;
        private const uint CtrlShiftNoRepeat = 0x4006;
        private const int Id = 1;
        private readonly TrayContext _owner;
        private readonly string _stalledMessage;
        private volatile uint _threadId;
        private volatile bool _disposed;
        internal volatile bool Requested;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMessage
        {
            internal IntPtr Window;
            internal uint Message;
            internal UIntPtr WParam;
            internal IntPtr LParam;
            internal uint Time;
            internal Point Point;
            internal uint Private;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        [DllImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)]
        private static extern int GetMessage(out NativeMessage message, IntPtr hwnd, uint first, uint last);

        [DllImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
        private static extern bool PostThreadMessage(uint threadId, uint message, UIntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        internal EmergencyExit(TrayContext owner)
        {
            _owner = owner;
            _stalledMessage = owner.L("Error.EmergencyStalled");
            var thread = new Thread(Listen) { IsBackground = true, Name = "QuickZoom emergency exit" };
            thread.Start();
        }

        internal void RequestFromHook()
        {
            uint id = _threadId;
            if (id != 0 && !_disposed && !Requested)
                PostThreadMessage(id, HotkeyMessage, (UIntPtr)Id, IntPtr.Zero);
        }

        private void Listen()
        {
            bool registered = false;
            try
            {
                registered = RegisterHotKey(IntPtr.Zero, Id, CtrlShiftNoRepeat, (uint)Keys.F11);
                if (!registered) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                _threadId = GetCurrentThreadId();
                while (!_disposed)
                {
                    int result = GetMessage(out var message, IntPtr.Zero, 0, 0);
                    if (result == 0 || _disposed) break;
                    if (result < 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    if (message.Message != HotkeyMessage || message.WParam != Id) continue;
                    Requested = true;
                    try
                    {
                        _owner._uiInvoker.BeginInvoke((MethodInvoker)(() =>
                        {
                            if (!_owner._runtimeStopped) _owner.ExitThread();
                        }));
                    }
                    catch (InvalidOperationException) { }
                    if (SpinWait.SpinUntil(() => _disposed, 1500)) break;
                    if (MessageBox.Show(_stalledMessage, "QuickZoom", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                        MessageBoxOptions.DefaultDesktopOnly) == DialogResult.Yes && !_disposed)
                    {
                        _owner.TryRestoreBeforeForcedExit();
                        Environment.Exit(1);
                    }
                }
            }
            catch (Exception ex)
            {
                ErrorLog.WriteThrottled("EmergencyExit", ex);
                if (!_disposed)
                    _owner.RunOnUiThread("EmergencyExit.Unavailable", () =>
                        StartupDialogs.ShowWarning("QuickZoom", "Ctrl+Shift+F11", _owner.L("Error.EmergencyUnavailable")));
            }
            finally
            {
                _threadId = 0;
                if (registered) UnregisterHotKey(IntPtr.Zero, Id);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            uint id = _threadId;
            if (id != 0) PostThreadMessage(id, QuitMessage, UIntPtr.Zero, IntPtr.Zero);
        }
    }

    private void TryRestoreBeforeForcedExit()
    {
        // Only make best-effort native resets for effects this process owns.
        // Never access a WinForms control from the emergency thread.
        if (_screenshotMode) return;
        if (_magActive && _useFullscreenBackend)
        {
            try
            {
                var identity = IdentityColorEffect;
                ResetInputTransform();
                MagSetFullscreenTransform(1, 0, 0);
                MagSetFullscreenColorEffect(ref identity);
            }
            catch (Exception ex) { ErrorLog.WriteThrottled("EmergencyExit.Magnification", ex); }
        }
        if (_cursorEnhancementApplied) _restoreSystemCursors();
    }
}
