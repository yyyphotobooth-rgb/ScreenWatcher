using System.Drawing;
using System.Runtime.InteropServices;
using ScreenWatcher.Capture;

namespace ScreenWatcher.GunSwap;

/// <summary>Everything the owner-only modes (gun swap, ใบฟ้า, บัพมอน) do to the outside world (faked in tests).</summary>
public interface IGunInput
{
    bool IsForeground(IntPtr game);

    /// <summary>No input may go out yet: the user holds a button, or (game not in front) has just typed or
    /// moved the mouse, or the game is minimised. Not a failure.</summary>
    bool MustWait(IntPtr game) => UserBusy();

    /// <summary>Brings the game to the front if it is not (<see cref="ActivatingInput"/>). True: it is in
    /// front now. The next input gives the focus back; without one, call <see cref="GiveBack"/>.</summary>
    bool Activate(IntPtr game) => IsForeground(game);

    void GiveBack() { }

    /// <summary>One press of ALT, only to make Windows allow the activation.</summary>
    void TapAlt() { }

    /// <summary>The user is holding a mouse button or Shift/Ctrl/Alt: input now would mix with theirs.</summary>
    bool UserBusy();

    /// <summary>Left double-click at a client point, cursor put back afterwards. False when nothing was
    /// clicked (game not in front, or another window lies over that point).</summary>
    bool DoubleClick(IntPtr game, Point client);

    /// <summary>One left click at a client point (the ✕ of a popup), otherwise like <see cref="DoubleClick"/>.</summary>
    bool Click(IntPtr game, Point client);

    /// <summary>One press of the "i" key. False when the game is not in front.</summary>
    bool PressInventoryKey(IntPtr game);

    /// <summary>Mouse wheel over a client point, cursor put back afterwards (notches: negative = down).
    /// False when it was not fully done (game not in front, another window over the point, or the user
    /// started holding a button meanwhile).</summary>
    bool Wheel(IntPtr game, Point client, int notches);
}

/// <summary>
/// The app's ONLY input to the game, for the owner-only modes (CLAUDE.md, Rules): plain SendInput
/// mouse and keyboard events, like a hand on the mouse. No hooks, no injection, no memory access, no
/// messages posted to the game window. Switching to the game and back is in GameWindow.cs.
/// </summary>
public sealed class SendInputGunInput : IGunInput
{
    const uint MOVE = 0x0001, LEFTDOWN = 0x0002, LEFTUP = 0x0004, WHEEL = 0x0800, VIRTUALDESK = 0x4000, ABSOLUTE = 0x8000;
    const uint KEYUP = 0x0002, SCANCODE = 0x0008;
    const ushort ScanI = 0x17;   // the physical "i" key, whatever the keyboard language
    const ushort ScanAlt = 0x38;

    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput { public int Dx, Dy; public uint Data, Flags, Time; public nint Extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }

    [StructLayout(LayoutKind.Sequential)]
    struct Input { public uint Type; public InputUnion U; }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativeMethods.POINT p);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(NativeMethods.POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    static readonly int[] BusyKeys = [0x01, 0x02, 0x04, 0x05, 0x06, 0x10, 0x11, 0x12];   // mouse buttons, Shift, Ctrl, Alt

    public bool IsForeground(IntPtr game) => game != IntPtr.Zero && GetForegroundWindow() == game;

    public bool UserBusy() => BusyKeys.Any(k => GetAsyncKeyState(k) < 0);

    public bool DoubleClick(IntPtr game, Point client) => Clicks(game, client, 2);

    public bool Click(IntPtr game, Point client) => Clicks(game, client, 1);

    bool Clicks(IntPtr game, Point client, int count)
    {
        var target = new NativeMethods.POINT { X = client.X, Y = client.Y };
        if (!NativeMethods.ClientToScreen(game, ref target) || !GetCursorPos(out var old)) return false;
        if (!IsForeground(game) || GetAncestor(WindowFromPoint(target), 2 /* GA_ROOT */) != game) return false;
        try
        {
            if (!Send(Move(target))) return false;
            Thread.Sleep(80);
            if (!IsForeground(game)) return false;
            // Each button event goes out together with the position, so a moving hand cannot make a
            // click land on a neighbouring item.
            for (int i = 0; i < count; i++)
            {
                if (i > 0) Thread.Sleep(60);
                bool down = Send(Move(target), Mouse(LEFTDOWN));
                Thread.Sleep(40);
                Send(Move(target), Mouse(LEFTUP));
                if (!down) return false;
            }
            Thread.Sleep(80);
            return true;
        }
        finally { Send(Move(old)); }
    }

    public bool PressInventoryKey(IntPtr game) => Press(game, ScanI);

    public void TapAlt()
    {
        Send(Key(ScanAlt, SCANCODE));
        Send(Key(ScanAlt, SCANCODE | KEYUP));
    }

    bool Press(IntPtr game, ushort scan)
    {
        if (!IsForeground(game)) return false;
        bool down = Send(Key(scan, SCANCODE));
        Thread.Sleep(50);
        Send(Key(scan, SCANCODE | KEYUP));
        return down;
    }

    public bool Wheel(IntPtr game, Point client, int notches)
    {
        var target = new NativeMethods.POINT { X = client.X, Y = client.Y };
        if (!NativeMethods.ClientToScreen(game, ref target) || !GetCursorPos(out var old)) return false;
        if (!IsForeground(game) || GetAncestor(WindowFromPoint(target), 2 /* GA_ROOT */) != game) return false;
        try
        {
            if (!Send(Move(target))) return false;
            Thread.Sleep(80);
            for (int i = 0; i < Math.Abs(notches); i++)
            {
                if (!IsForeground(game) || UserBusy()) return false;
                if (!Send(Move(target), Mouse(WHEEL, data: notches > 0 ? 120 : -120))) return false;
                Thread.Sleep(30);
            }
            Thread.Sleep(80);
            return true;
        }
        finally { Send(Move(old)); }
    }

    static bool Send(params Input[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;

    static Input Mouse(uint flags, int x = 0, int y = 0, int data = 0) =>
        new() { Type = 0, U = new() { Mouse = new() { Dx = x, Dy = y, Data = unchecked((uint)data), Flags = flags } } };

    static Input Key(ushort scan, uint flags) => new() { Type = 1, U = new() { Key = new() { Scan = scan, Flags = flags } } };

    static Input Move(NativeMethods.POINT p)
    {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        return Mouse(MOVE | ABSOLUTE | VIRTUALDESK, (int)Math.Ceiling((p.X - vx) * 65536.0 / vw), (int)Math.Ceiling((p.Y - vy) * 65536.0 / vh));
    }
}
