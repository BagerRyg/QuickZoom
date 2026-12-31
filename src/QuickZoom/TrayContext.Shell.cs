using System.Runtime.InteropServices;

namespace QuickZoom;

internal sealed partial class TrayContext
{
    // Use the shell's add/modify result as the readiness signal. A local
    // Visible flag alone cannot establish that Explorer accepted the icon.
    private sealed class ShellMessageWindow : NativeWindow, IDisposable
    {
        private const uint Add = 0, Modify = 1, Delete = 2;
        private const uint MessageIconAndTip = 0x7;
        private const int TrayMessage = 0x8001;
        private const int IconId = 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NotifyIconData
        {
            public uint Size;
            public IntPtr Window;
            public uint Id, Flags, Callback;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public uint State, StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
            public uint InfoFlags;
            public Guid GuidItem;
            public IntPtr BalloonIcon;
        }

        [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", ExactSpelling = true)]
        private static extern bool Notify(uint operation, [In] ref NotifyIconData icon);

        private readonly TrayContext _owner;
        private readonly int _taskbarCreatedMessage;
        private bool _registered;

        internal ShellMessageWindow(TrayContext owner, int taskbarCreatedMessage)
        {
            _owner = owner;
            _taskbarCreatedMessage = taskbarCreatedMessage;
            CreateHandle(new CreateParams());
        }

        private NotifyIconData Data() => new()
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(),
            Window = Handle,
            Id = IconId,
            Tip = string.Empty,
            Info = string.Empty,
            InfoTitle = string.Empty
        };

        internal bool EnsureRegistered(Icon icon, string text)
        {
            NotifyIconData data = Data();
            data.Flags = MessageIconAndTip;
            data.Callback = TrayMessage;
            data.Icon = icon.Handle;
            data.Tip = text.Length > 127 ? text[..127] : text;
            // Keep the legacy event format so mouse and keyboard activation
            // both arrive as button-up messages, including the overflow menu.
            _registered = Notify(Modify, ref data) || Notify(Add, ref data);
            return _registered;
        }

        protected override void WndProc(ref Message m)
        {
            if (_taskbarCreatedMessage != 0 && m.Msg == _taskbarCreatedMessage)
                _owner.RunGuarded("Startup.TaskbarCreated", _owner.OnTaskbarCreated);
            else if (m.Msg == TrayMessage && m.WParam == IconId && _registered &&
                     m.LParam.ToInt64() is WM_LBUTTONUP or WM_RBUTTONUP)
                _owner.ExecuteTrayAction(() => _owner.ToggleTrayPopup(Cursor.Position));
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle == IntPtr.Zero) return;
            NotifyIconData data = Data();
            _registered = false;
            Notify(Delete, ref data);
            DestroyHandle();
        }
    }
}
