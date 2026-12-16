using System.Runtime.InteropServices;
using System.Text;

namespace RelayDesk;

// The RDP control reads the mouse and keyboard through this child window, which runs on its own thread.
internal static class RdpInputWindow
{
    const uint SetFocusMessage = 0x0007,
        KillFocusMessage = 0x0008,
        MouseMoveMessage = 0x0200;

    delegate bool EnumProc(IntPtr window, IntPtr state);

    [StructLayout(LayoutKind.Sequential)]
    struct LastInput
    {
        public int Size,
            Time;
    }

    [DllImport("user32.dll")]
    static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr state);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(Keys key);

    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInput info);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    internal static IntPtr Find(IntPtr host)
    {
        IntPtr found = 0;
        var name = new StringBuilder(64);
        EnumChildWindows(
            host,
            (window, _) =>
            {
                GetClassNameW(window, name, name.Capacity);
                if (name.ToString() == "IHWindowClass")
                    found = window;
                return found == 0;
            },
            0
        );
        return found != 0
            ? found
            : throw new InvalidOperationException("RDP 입력 창을 찾을 수 없다.");
    }

    internal static bool HasFocus(IntPtr input) => GetFocus() == input;

    internal static bool ModifierHeld() =>
        new[] { Keys.ShiftKey, Keys.ControlKey, Keys.Menu }.Any(k => GetAsyncKeyState(k) < 0);

    internal static int LocalIdle()
    {
        var info = new LastInput { Size = Marshal.SizeOf<LastInput>() };
        GetLastInputInfo(ref info);
        return Environment.TickCount - info.Time;
    }

    // The control drops mouse moves unless it believes it has focus. Only the notifications are sent,
    // so the window that really has focus keeps it.
    internal static void Nudge(IntPtr input, Point at, bool focused)
    {
        void Move(int x) => SendMessageW(input, MouseMoveMessage, 0, (at.Y << 16) | x);
        if (!focused)
            SendMessageW(input, SetFocusMessage, 0, 0);
        Move(at.X > 0 ? at.X - 1 : 1);
        Move(at.X);
        if (!focused)
            SendMessageW(input, KillFocusMessage, 0, 0);
    }
}
