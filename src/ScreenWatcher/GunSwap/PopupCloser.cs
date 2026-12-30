using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;

namespace ScreenWatcher.GunSwap;

/// <summary>
/// Owner-only: a popup with ✓/✕ buttons in the way of an owner mode's action is closed with ONE click on its
/// ✕, then the modes wait until it is gone. Never while the ship is not known to be alive, never on the
/// death dialog or a popup whose text cannot be judged, never while no mode has anything to do. Takes the shared
/// queue; a buff mode in the middle of its steps lends it. Polling thread only.
/// </summary>
public sealed class PopupCloser(PopupConfig config, IGunInput input, OwnerActionQueue queue, Func<DateTime>? clock = null)
{
    readonly Func<DateTime> _clock = clock ?? (() => DateTime.Now);
    Point? _clicked;       // the ✕ clicked: this popup is never clicked again
    DateTime _clickedAt;
    DateTime? _seenSince;  // how long a popup has been in view without a break
    int _absent;
    bool _stuck;

    /// <summary>Polling thread: something to journal (event name, details).</summary>
    public event Action<string, (string Key, object? Value)[]>? Logged;

    /// <summary>One poll. <paramref name="asker"/>: the mode whose action is waiting, null = none.
    /// True: the modes must send nothing on this poll (popup just clicked, or not gone yet).</summary>
    public bool Process(PopupView? view, DateTime now, IntPtr game, object? asker, bool alive)
    {
        if (view is not { } popup)
        {
            queue.Release(this);
            _seenSince = null;
            // Forgotten only after two polls without it: one unreadable frame is not a new popup.
            if (_clicked is not null && ++_absent >= 2)
            {
                Log(_stuck ? "popup_gone_late" : "popup_closed");
                Reset();
            }
            return false;
        }
        _absent = 0;
        _seenSince ??= now;
        // The buttons move with the number of text lines: elsewhere = another popup.
        if (_clicked is { } c && Math.Abs(c.Y - popup.Close.Y) <= 2)
        {
            if ((now - _clickedAt).TotalSeconds < config.CloseSeconds) return true;
            queue.Release(this);
            if (!_stuck) { _stuck = true; Log("popup_stays"); }
            return false;
        }
        if (asker is null || !alive || popup.Kind != PopupKind.Other || !input.IsForeground(game)) return false;
        if (input.UserBusy() || (now - _seenSince.Value).TotalSeconds < config.GraceSeconds) return true;
        if (!queue.TryInterrupt(this, asker)) return false;   // a swap is being verified: next poll
        var at = _clock();
        if (!input.Click(game, popup.Close)) { queue.Release(this); return false; }
        (_clicked, _clickedAt, _stuck) = (popup.Close, at, false);
        Log("popup_click", ("x", popup.Close.X), ("y", popup.Close.Y));
        return true;
    }

    /// <summary>The game window is gone.</summary>
    public void Reset()
    {
        queue.Release(this);
        _clicked = null;
        _seenSince = null;
        _absent = 0;
        _stuck = false;
    }

    void Log(string name, params (string Key, object? Value)[] fields)
    {
        try { Logged?.Invoke(name, fields); } catch (Exception) { }
    }
}
