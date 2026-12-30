using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.GunSwap;

/// <summary>
/// Owner-only "เปลี่ยนปืนอัตโนมัติ": while on, swaps the two guns by timer (blue equipped for BlueSeconds,
/// yellow for YellowSeconds). The timer runs from the double-click that made the swap (seeing the new gun
/// only confirms it), or from the first frame with the new gun after a swap by hand. Runs on the
/// watcher's polling thread: one call per poll, plus extra polls while <see cref="ExtraPollDelay"/> asks
/// for them (shortly before a swap is due and while one is verified). Acts only while the game is the foreground window.
/// MaxFailures failed swaps in a row switch it off. Off when created: the state is never saved.
/// </summary>
public sealed class GunSwapper(GunSwapConfig config, IGunInput input, Func<DateTime>? clock = null, OwnerActionQueue? queue = null)
{
    public const string WaitForeground = "รอหน้าเกม";

    readonly InventoryReader _reader = new(config);
    readonly OwnerActionQueue _queue = queue ?? new();
    readonly Func<DateTime> _clock = clock ?? (() => DateTime.Now);
    volatile bool _on, _restart;
    volatile string _status = "ปิด";

    Gun _gun;                    // equipped gun last read
    DateTime _since;             // when the click that equipped it was sent (by hand: when it was first seen)
    DateTime _nextTry;
    DateTime? _clickedAt;        // a swap is waiting to be verified
    DateTime? _unconfirmed;      // click of the last swap judged failed: it may still show up late
    Point? _target;              // the other gun, located on the last poll: clicked at once when due
    DateTime _targetAt;
    DateTime? _lastPoll;         // null: no usable frame or game not in front, so no extra polls
    DateTime _lastMiss;          // last whole-frame search that found no inventory
    DateTime? _hiddenSince;
    DateTime? _blockedSince;     // something needed has been missing since then
    int _failures;
    bool _keyPressed;            // "i" already sent for this absence of the inventory

    /// <summary>On/off (any thread; a switch-on starts from a clean state on the next poll).</summary>
    public bool On
    {
        get => _on;
        set
        {
            if (value && !_on) _restart = true;
            _on = value;
            if (!value) _status = "ปิด";
            else if (_restart) _status = "เริ่ม...";
        }
    }

    /// <summary>"ตอนนี้" text of the row.</summary>
    public string Status => _status;

    /// <summary>Polling thread: something to journal (event name, details).</summary>
    public event Action<string, (string Key, object? Value)[]>? Logged;

    /// <summary>One poll with a fresh frame. Returns the "stopped" alert when the mode switched itself off.</summary>
    public WatchEvent? Process(Frame frame, HudScale scale, DateTime now, IntPtr game)
    {
        if (!_on) { _queue.Release(this); return null; }
        if (_queue.BusyFor(this))
        {
            // Another mode is at work (it may have scrolled the grid): nothing seen now counts.
            Interrupt();
            _status = "รอคิว";
            return null;
        }
        // Extra polls do not repeat the expensive search of a frame without the inventory.
        bool search = (now - _lastMiss).Duration().TotalSeconds >= config.SearchSeconds;
        var view = _reader.Read(frame, scale, search);
        if (search && !view.Visible) _lastMiss = now;
        return Update(view, now, game, new Rectangle(0, 0, frame.Width, frame.Height));
    }

    /// <summary>Whole-frame searches for the inventory window so far.</summary>
    public int Searches => _reader.Searches;

    DateTime Due
    {
        get
        {
            var due = _since.AddSeconds(SetSeconds(_gun));
            return due > _nextTry ? due : _nextTry;
        }
    }

    double SetSeconds(Gun gun) => gun == Gun.Blue ? config.BlueSeconds : config.YellowSeconds;

    /// <summary>Time until the next poll on top of the normal ones, null when none is needed: every
    /// FastPollMs within FastWindowSeconds of the due time and while a swap is verified, and one exactly
    /// at the due time.</summary>
    public TimeSpan? ExtraPollDelay(DateTime now)
    {
        if (!_on || _restart || _lastPoll is not { } last) return null;
        var next = last.AddMilliseconds(config.FastPollMs);
        if (_clickedAt is null)
        {
            if (_gun == Gun.Unknown) return null;
            var due = Due;
            if (Math.Abs((due - now).TotalSeconds) > config.FastWindowSeconds) return null;
            if (due > last && due < next) next = due;   // also when it passed during the last poll
        }
        return next > now ? next - now : TimeSpan.Zero;
    }

    /// <summary>Start of a poll, before the frame is captured: when the swap is due and the other gun was
    /// located moments ago, click there at once. True when a click was sent.</summary>
    public bool ClickIfDue(IntPtr game)
    {
        if (!_on || _restart || _clickedAt is not null || _gun == Gun.Unknown || _target is not { } target) return false;
        var now = _clock();
        if (now < Due || (now - _targetAt).TotalSeconds > config.TargetMaxAgeSeconds) return false;
        return input.IsForeground(game) && !input.UserBusy() && Click(game, target);
    }

    bool Click(IntPtr game, Point target)
    {
        // Stamped before the ~0.3 s click sequence: always the same distance to the click itself.
        var at = _clock();
        if (!_queue.TryStart(this, at)) return false;
        _target = null;
        if (!input.DoubleClick(game, target)) { _queue.Release(this); return false; }
        _blockedSince = _unconfirmed = null;
        _clickedAt = _lastPoll = at;
        return true;
    }

    /// <summary>Logic only (tests): one poll.</summary>
    public WatchEvent? Update(InventoryView view, DateTime now, IntPtr game, Rectangle client)
    {
        if (!_on) return null;
        if (_restart)
        {
            _restart = false;
            _queue.Release(this);
            _gun = Gun.Unknown;
            _clickedAt = _blockedSince = _unconfirmed = _hiddenSince = null;
            _target = null;
            _nextTry = DateTime.MinValue;
            _failures = 0;
            _keyPressed = false;
        }
        _lastPoll = now;
        string? stop = Step(view, now, game);
        if (_clickedAt is null) _queue.Release(this);   // swap verified or judged failed
        if (stop is null) return null;
        On = false;
        Log("stopped", ("reason", stop));
        return new WatchEvent(WatchEventKind.Hud, config.StoppedMessage + stop, now, AlertIds.GunSwap, view.Visible ? view.Window : client);
    }

    /// <summary>Returns the reason when the mode must stop.</summary>
    string? Step(InventoryView view, DateTime now, IntPtr game)
    {
        if (view.Equipped != Gun.Unknown && view.Equipped != _gun)
        {
            // A click judged failed can still take effect late: it counts from that click too.
            var click = _clickedAt;
            if (click is null && _unconfirmed is { } u && (now - u).TotalSeconds <= 2 * config.VerifySeconds + config.RetrySeconds) click = u;
            if (_gun != Gun.Unknown)
                Log("swap", ("by", click is null ? "hand" : "auto"), ("from", Name(_gun)), ("to", Name(view.Equipped)),
                    ("set_s", SetSeconds(_gun)), ("actual_s", Seconds((click ?? now) - _since)), ("verify", click is null ? null : "ok"),
                    ("verify_s", click is { } c ? Seconds(now - c) : null));
            if (click is not null) _failures = 0;
            _gun = view.Equipped;
            _since = click ?? now;
            _clickedAt = _unconfirmed = null;
            _nextTry = DateTime.MinValue;
        }

        if (_clickedAt is { } at)
        {
            _status = "กำลังเปลี่ยน...";
            // A covered slot (tooltip) cannot be judged yet: give it NotFoundSeconds.
            _target = null;
            double limit = view.Equipped == Gun.Unknown ? config.NotFoundSeconds : config.VerifySeconds;
            if ((now - at).TotalSeconds < limit) return null;
            _unconfirmed = at;
            return Fail("กดเปลี่ยนแล้วแต่ช่องปืนไม่เปลี่ยน", now, at, view.Equipped == Gun.Unknown ? "unreadable" : "unchanged");
        }

        if (!input.IsForeground(game))
        {
            Interrupt();
            _status = WaitForeground;
            return null;
        }

        if (!view.Visible)
        {
            _status = "หาช่องเก็บของ";
            _target = null;
            _hiddenSince ??= now;
            if ((now - _hiddenSince.Value).TotalSeconds < config.HiddenSeconds) return null;
            if (!_keyPressed)
            {
                if (input.UserBusy() || !_queue.PressInventoryKey(input, game, now)) return null;
                _keyPressed = true;
                _blockedSince = now;
                Log("open_inventory");
                return null;
            }
            return Blocked("เปิดหน้าช่องเก็บของไม่ได้", now);
        }
        _hiddenSince = null;
        _keyPressed = false;
        // Holding a button may be dragging the window: locate the gun again before clicking.
        _target = view.Equipped == Gun.Unknown || input.UserBusy() ? null : view.OtherAt;
        _targetAt = now;

        if (_gun == Gun.Unknown)
        {
            _status = "?";
            return Blocked("อ่านปืนที่ใส่อยู่ไม่ได้", now);
        }

        double left = (_since - now).TotalSeconds + SetSeconds(_gun);
        _status = $"{Thai(_gun)} · {Math.Max(0, (int)Math.Ceiling(left))} วิ";
        if (now < Due) { _blockedSince = null; return null; }

        if (view.Equipped == Gun.Unknown) return Blocked("อ่านปืนที่ใส่อยู่ไม่ได้", now);
        if (view.OtherAt is not { } target) return Blocked("หาปืนอีกกระบอกไม่เจอ", now);
        if (input.UserBusy()) return null;   // the next poll tries again
        return Click(game, target) ? null : Blocked("กดในเกมไม่ได้ (มีหน้าต่างอื่นบัง)", now);
    }

    /// <summary>Something needed is missing: one failed swap per NotFoundSeconds without a break.</summary>
    string? Blocked(string reason, DateTime now)
    {
        _blockedSince ??= now;
        return (now - _blockedSince.Value).TotalSeconds >= config.NotFoundSeconds ? Fail(reason, now, null, "not clicked") : null;
    }

    string? Fail(string reason, DateTime now, DateTime? click, string verify)
    {
        _failures++;
        _clickedAt = _blockedSince = null;
        _nextTry = now.AddSeconds(config.RetrySeconds);
        Log("failed", ("reason", reason), ("equipped", Name(_gun)), ("set_s", _gun == Gun.Unknown ? null : SetSeconds(_gun)),
            ("actual_s", _gun == Gun.Unknown ? null : Seconds((click ?? now) - _since)), ("verify", verify), ("in_a_row", _failures));
        return _failures >= config.MaxFailures ? reason : null;
    }

    /// <summary>No frame, paused or game not in front: waits for things to appear start again.</summary>
    public void Interrupt()
    {
        _blockedSince = _hiddenSince = _lastPoll = null;
        _target = null;
    }

    /// <summary>The game window is gone: off, so nothing is typed into the login screen later.</summary>
    public void GameGone()
    {
        _queue.Release(this);
        if (!_on) return;
        On = false;
        Log("stopped", ("reason", "game window gone"));
    }

    void Log(string name, params (string Key, object? Value)[] fields)
    {
        try { Logged?.Invoke(name, fields); } catch (Exception) { }
    }

    static double Seconds(TimeSpan t) => Math.Round(t.TotalSeconds, 2);
    static string Name(Gun g) => g.ToString().ToLowerInvariant();
    static string Thai(Gun g) => g == Gun.Blue ? "น้ำเงิน" : "เหลือง";
}
