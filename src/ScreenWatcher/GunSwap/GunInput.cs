using System.Drawing;
using System.Runtime.InteropServices;
using ScreenWatcher.Capture;

namespace ScreenWatcher.GunSwap;

/// <summary>Everything the gun swap does to the outside world (faked in tests).</summary>
public interface IGunInput
{
    bool IsForeground(IntPtr game);

    /// <summary>The user is holding a mouse button or Shift/Ctrl/Alt: input now would mix with theirs.</summary>
    bool UserBusy();

    /// <summary>Left double-click at a client point, cursor put back afterwards. False when nothing was
    /// clicked (game not in front, or another window lies over that point).</summary>
    bool DoubleClick(IntPtr game, Point client);

    /// <summary>One press of the "i" key. False when the game is not in front.</summary>
    bool PressInventoryKey(IntPtr game);
}

/// <summary>
/// The app's ONLY input to the game, for the owner-only gun swap (CLAUDE.md, Rules): plain SendInput
/// mouse and keyboard events, like a hand on the mouse. No hooks, no injection, no memory access, no
/// messages posted to the game window, and never a focus change.
/// </summary>
public sealed class SendInputGunInput : IGunInput
{
    const uint MOVE = 0x0001, LEFTDOWN = 0x0002, LEFTUP = 0x0004, VIRTUALDESK = 0x4000, ABSOLUTE = 0x8000;
    const uint KEYUP = 0x0002, SCANCODE = 0x0008;
    const ushort ScanI = 0x17;   // the physical "i" key, whatever the keyboard language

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

    public bool DoubleClick(IntPtr game, Point client)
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
            for (int i = 0; i < 2; i++)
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

    public bool PressInventoryKey(IntPtr game)
    {
        if (!IsForeground(game)) return false;
        bool down = Send(Key(SCANCODE));
        Thread.Sleep(50);
        Send(Key(SCANCODE | KEYUP));
        return down;
    }

    static bool Send(params Input[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;

    static Input Mouse(uint flags, int x = 0, int y = 0) => new() { Type = 0, U = new() { Mouse = new() { Dx = x, Dy = y, Flags = flags } } };

    static Input Key(uint flags) => new() { Type = 1, U = new() { Key = new() { Scan = ScanI, Flags = flags } } };

    static Input Move(NativeMethods.POINT p)
    {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        return Mouse(MOVE | ABSOLUTE | VIRTUALDESK, (int)Math.Ceiling((p.X - vx) * 65536.0 / vw), (int)Math.Ceiling((p.Y - vy) * 65536.0 / vh));
    }
}
