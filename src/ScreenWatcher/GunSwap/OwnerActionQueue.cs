using ScreenWatcher.Config;
using ScreenWatcher.Detection;

namespace ScreenWatcher.GunSwap;

/// <summary>
/// One action at a time for the owner-only modes (gun swap, ใบฟ้า, บัพมอน): a mode sends input only while
/// it holds the queue, from its first input until the result was checked. Modes waiting get it in the
/// order they first asked; one that stops asking (each poll asks again) loses its place.
/// Polling thread only.
/// </summary>
public sealed class OwnerActionQueue
{
    static readonly TimeSpan AskAgainWithin = TimeSpan.FromSeconds(3), InventoryKeyGap = TimeSpan.FromSeconds(4);

    readonly List<(object Who, DateTime Asked)> _waiting = [];
    object? _holder, _lender;
    DateTime _keyAt = DateTime.MinValue;

    /// <summary>Asks for the queue. True: <paramref name="who"/> holds it now (or already did).</summary>
    public bool TryStart(object who, DateTime now)
    {
        if (ReferenceEquals(_holder, who)) return true;
        _waiting.RemoveAll(w => (now - w.Asked).Duration() > AskAgainWithin);
        int i = _waiting.FindIndex(w => ReferenceEquals(w.Who, who));
        if (i < 0) { i = _waiting.Count; _waiting.Add((who, now)); }
        else _waiting[i] = (who, now);
        if (_holder is not null || i > 0) return false;
        _waiting.RemoveAt(0);
        _holder = who;
        return true;
    }

    /// <summary>The popup closer's way in: takes a free queue at once, or borrows it from
    /// <paramref name="asker"/> when that is the holder (it is between two of its steps and gets the queue
    /// back on release). False: another mode holds it.</summary>
    public bool TryInterrupt(object who, object asker)
    {
        if (ReferenceEquals(_holder, who)) return true;
        if (_holder is not null)
        {
            if (!ReferenceEquals(_holder, asker)) return false;
            _lender = _holder;
        }
        _holder = who;
        return true;
    }

    public bool Holds(object who) => ReferenceEquals(_holder, who);

    /// <summary>Another mode is in the middle of its action.</summary>
    public bool BusyFor(object who) => _holder is not null && !ReferenceEquals(_holder, who);

    /// <summary>Done, or not wanted any more.</summary>
    public void Release(object who)
    {
        if (ReferenceEquals(_lender, who)) _lender = null;
        if (ReferenceEquals(_holder, who)) (_holder, _lender) = (_lender, null);
        _waiting.RemoveAll(w => ReferenceEquals(w.Who, who));
    }

    public bool InventoryKeyRecent(DateTime now) => (now - _keyAt).Duration() < InventoryKeyGap;

    /// <summary>Presses "i" unless some mode did so moments ago: a second press would shut the inventory again.</summary>
    public bool PressInventoryKey(IGunInput input, IntPtr game, DateTime now)
    {
        if (InventoryKeyRecent(now) || !input.PressInventoryKey(game)) return false;
        _keyAt = now;
        return true;
    }
}

/// <summary>What the watcher saw on one poll, for the two buff modes. <c>Ready</c>: the item bar has been
/// on screen and the ship alive for ReadySeconds (not a loading or login screen). <c>Alive</c>: not dead on this frame.</summary>
public readonly record struct BuffPoll(DateTime Now, IntPtr Game, bool Present, bool Gone, bool Ready, bool Alive = true);

/// <summary>
/// Shared part of the owner-only buff modes: on/off (never saved, off when created), the queue, and the
/// failure report, sent at once and then every RepeatMinutes until success, the buff is back or the mode is off.
/// </summary>
public abstract class BuffMode(AutoBuffConfig config, IGunInput input, OwnerActionQueue queue, string alertId, string doneMessage, string failedMessage, Func<DateTime>? clock)
{
    protected const string WaitQueue = "รอคิว", WaitRelease = "รอปล่อยเมาส์/ปุ่ม";

    /// <summary>"ตอนนี้" while <see cref="IGunInput.MustWait"/>.</summary>
    protected string WaitText => Input.UserBusy() ? WaitRelease : GunSwapper.WaitIdle;

    protected readonly AutoBuffConfig Config = config;
    protected readonly IGunInput Input = input;
    protected readonly OwnerActionQueue Queue = queue;
    readonly Func<DateTime> _clock = clock ?? (() => DateTime.Now);
    volatile bool _on, _restart;
    volatile string _status = "ปิด";
    DateTime? _reportedAt;

    public string AlertId { get; } = alertId;

    /// <summary>On/off (any thread; a switch-on starts from a clean state on the next poll).</summary>
    public bool On
    {
        get => _on;
        set
        {
            if (value && !_on) _restart = true;
            _on = value;
            Status = value ? "เริ่ม..." : "ปิด";
        }
    }

    /// <summary>"ตอนนี้" text of the line.</summary>
    public string Status { get => _status; protected set => _status = value; }

    /// <summary>Polling thread: something to journal (event name, details).</summary>
    public event Action<string, (string Key, object? Value)[]>? Logged;

    protected DateTime Clock() => _clock();
    protected bool Running => Queue.Holds(this);

    /// <summary>The next automatic try after one that did not bring the buff back.</summary>
    protected DateTime RetryAt { get; private set; }

    /// <summary>When an item was last used. The buff may still be on its way: nothing more is used before
    /// VerifySeconds are over, also after switching the mode off and on.</summary>
    protected DateTime UsedAt { get; set; } = DateTime.MinValue;

    /// <summary>First thing on every poll. False: nothing to do (off).</summary>
    protected bool Begin()
    {
        if (!_on)
        {
            if (Running) SwitchedOff(); else Queue.Release(this);
            return Running;
        }
        if (_restart && !Running)
        {
            _restart = false;
            Forget();
        }
        return true;
    }

    void Forget()
    {
        _reportedAt = null;
        RetryAt = DateTime.MinValue;
        Restarted();
    }

    protected virtual void Restarted() { }

    /// <summary>Switched off in the middle of an action (default: stop here).</summary>
    protected virtual void SwitchedOff() => Queue.Release(this);

    /// <summary>The conditions both modes share before an action. False: <see cref="Status"/> says why.</summary>
    protected bool MayStart(in BuffPoll p)
    {
        if (p.Present) { Forget(); Status = "มีบัพ"; }
        else if (!p.Ready) Status = "รอหน้าจอเกม";
        else if (!p.Gone || (p.Now - UsedAt).TotalSeconds < Config.VerifySeconds) Status = "รอดูบัพ...";
        else if (p.Now < RetryAt) Status = $"ลองใหม่ {RetryAt:HH:mm}";
        else if (Input.MustWait(p.Game)) Status = WaitText;
        else return true;
        return false;
    }

    /// <summary>In the middle of an action, or about to start one (the shared conditions, input aside).</summary>
    public bool WantsInput(in BuffPoll p) =>
        Running || (On && !p.Present && p.Ready && p.Gone && p.Now >= RetryAt && (p.Now - UsedAt).TotalSeconds >= Config.VerifySeconds);

    protected WatchEvent Done(DateTime now, string note = "", params (string, object?)[] fields)
    {
        Queue.Release(this);
        Forget();
        Status = "มีบัพ";
        Log("done", fields);
        return new WatchEvent(WatchEventKind.Hud, doneMessage + note, now, AlertId);
    }

    /// <summary>A failed action. <paramref name="wait"/>: the next try only after RepeatMinutes (an item may
    /// have been used up). Null when the last report is recent and nothing was tried since.</summary>
    protected WatchEvent? Failed(string reason, DateTime now, bool wait)
    {
        Queue.Release(this);
        var repeat = TimeSpan.FromMinutes(Config.RepeatMinutes);
        if (wait) RetryAt = now + repeat;
        if (!wait && _reportedAt is { } at && now - at < repeat) return null;
        _reportedAt = now;
        Log("failed", ("reason", reason));
        return new WatchEvent(WatchEventKind.Hud, failedMessage + reason, now, AlertId);
    }

    /// <summary>The game window is gone: off, so nothing is typed into the login screen later.</summary>
    public void GameGone()
    {
        Queue.Release(this);
        if (!_on) return;
        On = false;
        Restarted();
        Log("stopped", ("reason", "game window gone"));
    }

    protected void Log(string name, params (string Key, object? Value)[] fields)
    {
        try { Logged?.Invoke(name, fields); } catch (Exception) { }
    }
}
