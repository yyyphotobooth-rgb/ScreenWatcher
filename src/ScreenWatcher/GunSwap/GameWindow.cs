using System.Drawing;
using System.Runtime.InteropServices;

namespace ScreenWatcher.GunSwap;

/// <summary>The window manipulation of the owner-only modes (faked in tests): which window is in front,
/// z-order, and how long the user has been idle. Touches no game data.</summary>
public interface IGameWindow
{
    IntPtr Foreground();
    bool Exists(IntPtr window);
    bool IsMinimized(IntPtr window);

    /// <summary>SetForegroundWindow. Windows may refuse: check the foreground afterwards.</summary>
    void SetForeground(IntPtr window);

    /// <summary>The window directly above in the z-order; zero when there is none or it is an
    /// always-on-top one (inserting below that would make the window always-on-top too).</summary>
    IntPtr Above(IntPtr window);

    /// <summary>Puts <paramref name="window"/> right below <paramref name="above"/> without moving,
    /// sizing or activating it.</summary>
    void PlaceBelow(IntPtr window, IntPtr above);

    /// <summary>Milliseconds since the last keyboard or mouse input of any source (ours included).</summary>
    long InputAgeMs();
}

public sealed class Win32GameWindow : IGameWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size, Time; }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hWnd, uint command);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);

    public IntPtr Foreground() => GetForegroundWindow();
    public bool Exists(IntPtr window) => IsWindow(window);
    public bool IsMinimized(IntPtr window) => IsIconic(window);
    public void SetForeground(IntPtr window) => SetForegroundWindow(window);

    public IntPtr Above(IntPtr window)
    {
        IntPtr above = GetWindow(window, 3 /* GW_HWNDPREV */);
        return above == IntPtr.Zero || (GetWindowLong(above, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) != 0 ? IntPtr.Zero : above;
    }

    public void PlaceBelow(IntPtr window, IntPtr above) =>
        SetWindowPos(window, above, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE, NOMOVE, NOACTIVATE */);

    public long InputAgeMs()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Time) : 0;
    }
}

/// <summary>
/// The owner modes' input when the game is not in front: switch to it just before the action, send, then
/// give the focus back to the window that had it and put the game back where it was in the z-order.
/// Switching waits until the user has not typed or moved the mouse for IdleSeconds and holds no mouse
/// button or Shift/Ctrl/Alt, and never restores a minimised game. Nothing is ever made always-on-top.
/// When Windows refuses SetForegroundWindow: one tap of ALT, which releases the foreground lock
/// (documented with LockSetForegroundWindow), and one more try. Still refused: nothing is sent.
/// Polling thread only.
/// </summary>
public sealed class ActivatingInput(IGunInput inner, IGameWindow window, Func<DateTime>? clock = null, Action<int>? sleep = null) : IGunInput
{
    public const double IdleSeconds = 2;
    const int SettleMs = 150, RetryAfterSeconds = 2, OwnInputMs = 100;

    readonly Func<DateTime> _clock = clock ?? (() => DateTime.Now);
    readonly Action<int> _sleep = sleep ?? Thread.Sleep;
    DateTime _refusedAt = DateTime.MinValue;
    DateTime _userAt = DateTime.MinValue;    // the user's last input
    DateTime _ownUntil = DateTime.MinValue;  // input up to here was this app's
    IntPtr _game, _previous, _above;         // _previous != 0: switched, to be given back

    public event Action<string, (string Key, object? Value)[]>? Logged;

    public bool IsForeground(IntPtr game) => inner.IsForeground(game);
    public bool UserBusy() => inner.UserBusy();

    public bool MustWait(IntPtr game)
    {
        if (inner.UserBusy()) return true;
        if (inner.IsForeground(game)) return false;
        NoteUserInput();
        return window.IsMinimized(game) || (_clock() - _userAt).TotalSeconds < IdleSeconds;
    }

    /// <summary>Our own SendInput resets the system's idle time: input up to <see cref="_ownUntil"/> is not the user's.</summary>
    void NoteUserInput()
    {
        var at = _clock() - TimeSpan.FromMilliseconds(window.InputAgeMs());
        if (at > _ownUntil) _userAt = at;
    }

    public bool Activate(IntPtr game)
    {
        if (inner.IsForeground(game)) return true;
        if (game == IntPtr.Zero || MustWait(game)) return false;
        if ((_clock() - _refusedAt).Duration().TotalSeconds < RetryAfterSeconds) return false;
        (_game, _previous, _above) = (game, window.Foreground(), window.Above(game));
        window.SetForeground(game);
        bool alt = false;
        if (!inner.IsForeground(game))
        {
            alt = true;
            inner.TapAlt();
            window.SetForeground(game);
        }
        _sleep(SettleMs);   // the game must have the focus before anything is sent
        bool done = inner.IsForeground(game);
        Log(done ? "activated" : "activate_refused", ("alt", alt));
        if (!done)
        {
            _refusedAt = _clock();
            GiveBack();
        }
        return done;
    }

    public void GiveBack()
    {
        if (_previous == IntPtr.Zero) return;
        IntPtr previous = _previous, above = _above;
        _previous = IntPtr.Zero;
        if (above != IntPtr.Zero && window.Exists(above)) window.PlaceBelow(_game, above);
        if (window.Exists(previous))
        {
            window.SetForeground(previous);
            if (window.Foreground() != previous) Log("return_refused");
        }
        _ownUntil = _clock().AddMilliseconds(OwnInputMs);
    }

    bool Act(IntPtr game, Func<bool> send)
    {
        if (!Activate(game)) return false;
        NoteUserInput();
        try { return send(); }
        finally
        {
            _ownUntil = _clock().AddMilliseconds(OwnInputMs);
            if (_previous != IntPtr.Zero) _sleep(SettleMs);   // the game reads it before the focus leaves
            GiveBack();
        }
    }

    void Log(string name, params (string Key, object? Value)[] fields)
    {
        try { Logged?.Invoke(name, fields); } catch (Exception) { }
    }

    public void TapAlt() => inner.TapAlt();
    public bool DoubleClick(IntPtr game, Point client) => Act(game, () => inner.DoubleClick(game, client));
    public bool Click(IntPtr game, Point client) => Act(game, () => inner.Click(game, client));
    public bool PressInventoryKey(IntPtr game) => Act(game, () => inner.PressInventoryKey(game));
    public bool Wheel(IntPtr game, Point client, int notches) => Act(game, () => inner.Wheel(game, client, notches));
}
