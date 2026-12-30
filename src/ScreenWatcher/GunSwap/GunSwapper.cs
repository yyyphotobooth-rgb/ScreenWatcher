using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.GunSwap;

/// <summary>
/// Owner-only "เปลี่ยนปืนอัตโนมัติ": while on, swaps the two guns by timer (blue equipped for BlueSeconds,
/// yellow for YellowSeconds; any change of the equipped gun, by hand too, restarts the timer). Runs on
/// the watcher's polling thread, one call per poll. Acts only while the game is the foreground window.
/// MaxFailures failed swaps in a row switch it off. Off when created: the state is never saved.
/// </summary>
public sealed class GunSwapper(GunSwapConfig config, IGunInput input)
{
    public const string WaitForeground = "รอหน้าเกม";

    readonly InventoryReader _reader = new(config);
    volatile bool _on, _restart;
    volatile string _status = "ปิด";

    Gun _gun;                    // equipped gun last read
    DateTime _since;             // when it was first seen equipped
    DateTime _nextTry;
    DateTime? _clickedAt;        // a swap is waiting to be verified
    DateTime? _blockedSince;     // something needed has been missing since then
    int _hidden, _failures;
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
        if (!_on) return null;
        return Update(_reader.Read(frame, scale), now, game, new Rectangle(0, 0, frame.Width, frame.Height));
    }

    /// <summary>Logic only (tests): one poll.</summary>
    public WatchEvent? Update(InventoryView view, DateTime now, IntPtr game, Rectangle client)
    {
        if (!_on) return null;
        if (_restart)
        {
            _restart = false;
            _gun = Gun.Unknown;
            _clickedAt = _blockedSince = null;
            _nextTry = DateTime.MinValue;
            _hidden = _failures = 0;
            _keyPressed = false;
        }
        string? stop = Step(view, now, game);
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
            if (_gun != Gun.Unknown)
                Log("swap", ("by", _clickedAt is null ? "hand" : "auto"), ("from", Name(_gun)), ("to", Name(view.Equipped)),
                    ("after_s", (now - _since).TotalSeconds), ("verify_s", _clickedAt is { } c ? (now - c).TotalSeconds : null));
            if (_clickedAt is not null) _failures = 0;
            _gun = view.Equipped;
            _since = now;
            _clickedAt = null;
            _nextTry = DateTime.MinValue;
        }

        if (_clickedAt is { } at)
        {
            _status = "กำลังเปลี่ยน...";
            // A covered slot (tooltip) cannot be judged yet: give it NotFoundSeconds.
            double limit = view.Equipped == Gun.Unknown ? config.NotFoundSeconds : config.VerifySeconds;
            return (now - at).TotalSeconds >= limit ? Fail("กดเปลี่ยนแล้วแต่ช่องปืนไม่เปลี่ยน", now) : null;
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
            if (++_hidden < config.HiddenPolls) return null;
            if (!_keyPressed)
            {
                if (input.UserBusy() || !input.PressInventoryKey(game)) return null;
                _keyPressed = true;
                _blockedSince = now;
                Log("open_inventory");
                return null;
            }
            return Blocked("เปิดหน้าช่องเก็บของไม่ได้", now);
        }
        _hidden = 0;
        _keyPressed = false;

        if (_gun == Gun.Unknown)
        {
            _status = "?";
            return Blocked("อ่านปืนที่ใส่อยู่ไม่ได้", now);
        }

        double left = (_gun == Gun.Blue ? config.BlueSeconds : config.YellowSeconds) - (now - _since).TotalSeconds;
        _status = $"{Thai(_gun)} · {Math.Max(0, (int)Math.Ceiling(left))} วิ";
        if (left > 0 || now < _nextTry) { _blockedSince = null; return null; }

        if (view.Equipped == Gun.Unknown) return Blocked("อ่านปืนที่ใส่อยู่ไม่ได้", now);
        if (view.OtherAt is not { } target) return Blocked("หาปืนอีกกระบอกไม่เจอ", now);
        if (input.UserBusy()) return null;   // the next poll tries again
        if (!input.DoubleClick(game, target)) return Blocked("กดในเกมไม่ได้ (มีหน้าต่างอื่นบัง)", now);
        _blockedSince = null;
        _clickedAt = now;
        return null;
    }

    /// <summary>Something needed is missing: one failed swap per NotFoundSeconds without a break.</summary>
    string? Blocked(string reason, DateTime now)
    {
        _blockedSince ??= now;
        return (now - _blockedSince.Value).TotalSeconds >= config.NotFoundSeconds ? Fail(reason, now) : null;
    }

    string? Fail(string reason, DateTime now)
    {
        _failures++;
        _clickedAt = _blockedSince = null;
        _nextTry = now.AddSeconds(config.RetrySeconds);
        Log("failed", ("reason", reason), ("equipped", Name(_gun)), ("in_a_row", _failures));
        return _failures >= config.MaxFailures ? reason : null;
    }

    /// <summary>No frame, paused or game not in front: waits for things to appear start again.</summary>
    public void Interrupt()
    {
        _blockedSince = null;
        _hidden = 0;
    }

    /// <summary>The game window is gone: off, so nothing is typed into the login screen later.</summary>
    public void GameGone()
    {
        if (!_on) return;
        On = false;
        Log("stopped", ("reason", "game window gone"));
    }

    void Log(string name, params (string Key, object? Value)[] fields)
    {
        try { Logged?.Invoke(name, fields); } catch (Exception) { }
    }

    static string Name(Gun g) => g.ToString().ToLowerInvariant();
    static string Thai(Gun g) => g == Gun.Blue ? "น้ำเงิน" : "เหลือง";
}
