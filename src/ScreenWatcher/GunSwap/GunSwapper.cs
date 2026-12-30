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
/// for them (shortly before a swap is due and while one is verified). With another window in front, each input
/// switches to the game and back (<see cref="IGunInput.Activate"/>).
/// It never switches itself off: after MaxFailures failed swaps in a row it reports the problem once, sends
/// nothing for PauseSeconds and tries again, for as long as it takes (one more message after LongFailMinutes,
/// one when it works again). With the game window gone it waits until <see cref="GameReady"/>.
/// Off when created: the state is never saved.
/// </summary>
public sealed class GunSwapper(GunSwapConfig config, IGunInput input, Func<DateTime>? clock = null, OwnerActionQueue? queue = null)
{
    public const string WaitForeground = "รอหน้าเกม", WaitGame = "รอเข้าเกม", WaitIdle = "รอคุณว่าง";

    readonly InventoryReader _reader = new(config);
    readonly OwnerActionQueue _queue = queue ?? new();
    readonly Func<DateTime> _clock = clock ?? (() => DateTime.Now);
    volatile bool _on, _restart;
    volatile string _status = "ปิด";

    Gun _gun;                    // equipped gun last read
    DateTime _since;             // when the click that equipped it was sent (by hand: when it was first seen)
    DateTime _nextTry;
    DateTime? _clickedAt;        // a swap is waiting to be verified
    bool _refused;               // the last click failed because the game could not be brought forward
    DateTime? _unconfirmed;      // click of the last swap judged failed: it may still show up late
    Point? _target;              // the other gun, located on the last poll: clicked at once when due
    DateTime _targetAt;
    DateTime? _lastPoll;         // null: no usable frame, so no extra polls
    DateTime _lastMiss;          // last whole-frame search that found no inventory
    DateTime? _hiddenSince;
    DateTime? _blockedSince;     // something needed has been missing since then
    int _failures;
    bool _keyPressed;            // "i" already sent on this try
    DateTime _pauseUntil;        // after a problem: no input before this
    bool _problem, _longReported;
    double _failingSeconds;      // since the problem was reported, without the time nothing could be tried
    WatchEvent? _say;
    volatile bool _gameGone;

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

    /// <summary>A swap is due within FastWindowSeconds, or the inventory must be opened: something in the way
    /// (a popup) should go now. Not while a swap is verified or during a pause.</summary>
    public bool WantsInput(DateTime now)
    {
        if (!_on || _gameGone || _clickedAt is not null) return false;
        if (_restart) return true;
        var soon = now.AddSeconds(config.FastWindowSeconds);
        return soon >= _pauseUntil && (_gun == Gun.Unknown || _hiddenSince is not null || soon >= Due);
    }

    /// <summary>One poll with a fresh frame. Returns a message about a problem or its end.</summary>
    public WatchEvent? Process(Frame frame, HudScale scale, DateTime now, IntPtr game)
    {
        if (!_on) { _queue.Release(this); return null; }
        if (_gameGone) { _status = WaitGame; return null; }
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
        if (!_on || _restart || _gameGone || _clickedAt is not null || _gun == Gun.Unknown || _target is not { } target) return false;
        var now = _clock();
        if (now < Due || (now - _targetAt).TotalSeconds > config.TargetMaxAgeSeconds) return false;
        return !input.MustWait(game) && Click(game, target);
    }

    bool Click(IntPtr game, Point target)
    {
        if (!_queue.TryStart(this, _clock())) return false;
        _refused = !input.Activate(game);
        if (_refused) { _queue.Release(this); return false; }
        // Stamped before the ~0.3 s click sequence: always the same distance to the click itself.
        var at = _clock();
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
            _keyPressed = _problem = _longReported = false;
            _pauseUntil = DateTime.MinValue;
        }
        if (_problem && _lastPoll is { } last) _failingSeconds += Math.Clamp((now - last).TotalSeconds, 0, 2);
        _lastPoll = now;
        _say = null;
        Step(view, now, game);
        if (_clickedAt is null) _queue.Release(this);   // swap verified or judged failed
        return _say is { } e ? e with { Crop = view.Visible ? view.Window : client } : null;
    }

    void Say(string message, DateTime now) => _say = new WatchEvent(WatchEventKind.Hud, message, now, AlertIds.GunSwap);

    void Step(InventoryView view, DateTime now, IntPtr game)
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
            if (click is not null)
            {
                _failures = 0;
                if (_problem)
                {
                    Log("recovered", ("failing_s", Math.Round(_failingSeconds)));
                    Say(config.RecoveredMessage, now);
                }
                _problem = false;
            }
            _gun = view.Equipped;
            _since = click ?? now;
            _clickedAt = _unconfirmed = null;
            _nextTry = _pauseUntil = DateTime.MinValue;
        }

        if (_clickedAt is { } at)
        {
            _status = "กำลังเปลี่ยน...";
            // A covered slot (tooltip) cannot be judged yet: give it NotFoundSeconds.
            _target = null;
            double limit = view.Equipped == Gun.Unknown ? config.NotFoundSeconds : config.VerifySeconds;
            if ((now - at).TotalSeconds < limit) return;
            _unconfirmed = at;
            Fail("กดเปลี่ยนแล้วแต่ช่องปืนไม่เปลี่ยน", now, at, view.Equipped == Gun.Unknown ? "unreadable" : "unchanged");
            return;
        }

        if (now < _pauseUntil)
        {
            _status = $"ลองใหม่ใน {(int)Math.Ceiling((_pauseUntil - now).TotalSeconds)} วิ";
            _target = null;
            _blockedSince = _hiddenSince = null;
            return;
        }

        if (!view.Visible)
        {
            _status = "หาช่องเก็บของ";
            _target = null;
            _hiddenSince ??= now;
            if ((now - _hiddenSince.Value).TotalSeconds < config.HiddenSeconds) return;
            if (!_keyPressed)
            {
                if (_queue.InventoryKeyRecent(now)) return;
                if (input.MustWait(game)) { _status = input.UserBusy() ? _status : WaitIdle; return; }
                if (!input.Activate(game)) { NotInFront(now); return; }
                if (!_queue.PressInventoryKey(input, game, now)) return;
                _keyPressed = true;
                _blockedSince = now;
                Log("open_inventory");
                return;
            }
            Blocked("เปิดหน้าช่องเก็บของไม่ได้", now);
            return;
        }
        _hiddenSince = null;
        _keyPressed = false;
        // Holding a button may be dragging the window: locate the gun again before clicking.
        _target = view.Equipped == Gun.Unknown || input.UserBusy() ? null : view.OtherAt;
        _targetAt = now;

        if (_gun == Gun.Unknown)
        {
            _status = "?";
            Blocked("อ่านปืนที่ใส่อยู่ไม่ได้", now);
            return;
        }

        double left = (_since - now).TotalSeconds + SetSeconds(_gun);
        _status = $"{Thai(_gun)} · {Math.Max(0, (int)Math.Ceiling(left))} วิ";
        if (now < Due) { _blockedSince = null; return; }

        if (view.Equipped == Gun.Unknown) Blocked("อ่านปืนที่ใส่อยู่ไม่ได้", now);
        else if (view.OtherAt is not { } target) Blocked("หาปืนอีกกระบอกไม่เจอ", now);
        else if (input.MustWait(game)) { _status = input.UserBusy() ? _status : WaitIdle; _blockedSince = null; }
        else if (!Click(game, target))
        {
            if (_refused) NotInFront(now);
            else Blocked("กดในเกมไม่ได้ (มีหน้าต่างอื่นบัง)", now);
        }
    }

    void NotInFront(DateTime now)
    {
        _status = WaitForeground;
        Blocked("สลับไปหน้าเกมไม่ได้", now);
    }

    /// <summary>Something needed is missing: one failed swap per NotFoundSeconds without a break.</summary>
    void Blocked(string reason, DateTime now)
    {
        _blockedSince ??= now;
        if ((now - _blockedSince.Value).TotalSeconds >= config.NotFoundSeconds) Fail(reason, now, null, "not clicked");
    }

    void Fail(string reason, DateTime now, DateTime? click, string verify)
    {
        _failures++;
        _clickedAt = _blockedSince = null;
        _keyPressed = false;   // the next try may press "i" once more
        _nextTry = now.AddSeconds(config.RetrySeconds);
        Log("failed", ("reason", reason), ("equipped", Name(_gun)), ("set_s", _gun == Gun.Unknown ? null : SetSeconds(_gun)),
            ("actual_s", _gun == Gun.Unknown ? null : Seconds((click ?? now) - _since)), ("verify", verify), ("in_a_row", _failures));
        if (_failures < config.MaxFailures) return;

        _failures = 0;
        _nextTry = _pauseUntil = now.AddSeconds(config.PauseSeconds);
        if (!_problem)
        {
            (_problem, _longReported, _failingSeconds) = (true, false, 0);
            Log("problem", ("reason", reason));
            Say(config.ProblemMessage + reason, now);
        }
        else if (!_longReported && _failingSeconds > config.LongFailMinutes * 60)
        {
            _longReported = true;
            Log("problem_long", ("reason", reason), ("failing_s", Math.Round(_failingSeconds)));
            Say(config.LongProblemMessage + reason, now);
        }
    }

    /// <summary>No frame or paused: waits for things to appear start again.</summary>
    public void Interrupt()
    {
        _blockedSince = _hiddenSince = _lastPoll = null;
        _target = null;
    }

    /// <summary>Nothing may be sent now (ship dead, popup being closed): like <see cref="Interrupt"/>, with a status.</summary>
    public void Suspend(string status)
    {
        if (!_on) { _queue.Release(this); return; }
        Interrupt();
        _status = _gameGone ? WaitGame : status;
    }

    /// <summary>The game window is gone: stays on, but sends nothing before <see cref="GameReady"/>, so nothing
    /// is typed into the login screen.</summary>
    public void GameGone()
    {
        _queue.Release(this);
        if (!_on) { _gameGone = false; return; }
        Interrupt();
        _status = WaitGame;
        if (_gameGone) return;
        _gameGone = _restart = true;   // starts from a clean state when the game is back
        Log("waiting", ("reason", "game window gone"));
    }

    /// <summary>The game is on screen with the item bar seen and the ship alive for ReadySeconds.</summary>
    public void GameReady() => _gameGone = false;

    void Log(string name, params (string Key, object? Value)[] fields)
    {
        try { Logged?.Invoke(name, fields); } catch (Exception) { }
    }

    static double Seconds(TimeSpan t) => Math.Round(t.TotalSeconds, 2);
    static string Name(Gun g) => g.ToString().ToLowerInvariant();
    static string Thai(Gun g) => g == Gun.Blue ? "น้ำเงิน" : "เหลือง";
}
