using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;

namespace ScreenWatcher.GunSwap;

/// <summary>What a buff mode needs of the inventory. <c>Item</c>: where to double-click its item
/// (null: not in view). <c>Grid</c>: a point over the item grid for the wheel.</summary>
public readonly record struct CardView(bool Visible, bool GunsVisible, Point? Item, Point Grid);

/// <summary>
/// Uses an inventory item to bring a buff back: opens the inventory if needed, finds the item by its
/// picture (<paramref name="visibleFirst"/>: on the page in view before scrolling; else, or when it is not
/// there, at the bottom of the grid), double-clicks it, scrolls back to the top until both guns are in view
/// again (the gun swap needs them) and checks that the buff came back. One step per poll, holding the queue
/// from the first input to the end. Whatever goes wrong after scrolling down, it scrolls back up.
/// </summary>
public abstract class InventoryBuffMode(AutoBuffConfig config, IGunInput input, OwnerActionQueue queue, string alertId, string doneMessage, string failedMessage,
    bool visibleFirst, string item, string itemShort, string working, Func<DateTime>? clock)
    : BuffMode(config, input, queue, alertId, doneMessage, failedMessage, clock)
{
    enum Step { Open, Find, Back }

    Step _step;
    bool _keyPressed, _cancelled, _scrolled, _refused;
    int _hidden, _upTries, _upPolls;
    double _spent;               // seconds of this step in which input was possible
    DateTime _lastPoll;
    DateTime? _clickedAt;
    string? _problem;

    /// <summary>One poll. <paramref name="waitFor"/>: a further condition is not met yet (status text), null = go.
    /// <paramref name="look"/>: reads the inventory, called only when needed.</summary>
    protected WatchEvent? Run(in BuffPoll p, string? waitFor, Func<CardView> look)
    {
        if (!Begin()) return null;
        if (!Running)
        {
            if (!MayStart(p)) return null;
            if (waitFor is not null) { Status = waitFor; return null; }
            if (!Queue.TryStart(this, p.Now)) { Status = WaitQueue; return null; }
            _step = Step.Open;
            _keyPressed = _cancelled = _scrolled = _refused = false;
            _hidden = 0;
            _spent = 0;
            _clickedAt = null;
            _problem = null;
            _lastPoll = p.Now;
            Log("start");
        }

        // Time with the ship dead or the user in the way does not count.
        bool free = p.Alive && !Input.MustWait(p.Game);
        if (free) _spent += Math.Clamp((p.Now - _lastPoll).TotalSeconds, 0, 2);
        _lastPoll = p.Now;
        if (!free) { Status = !p.Alive ? "รอยานเกิดใหม่" : WaitText; return null; }

        Status = working;
        var view = look();
        switch (_step)
        {
            case Step.Open:
                if (!view.Visible)
                {
                    // One poll without it may be something passing over the window.
                    if (++_hidden >= 2 && !_keyPressed && Queue.PressInventoryKey(Input, p.Game, p.Now)) { _keyPressed = true; Log("open_inventory"); }
                    return _spent >= Config.StepSeconds ? Failed("เปิดหน้าช่องเก็บของไม่ได้", p.Now, wait: true) : null;
                }
                if (visibleFirst && !_scrolled && view.Item is { } here)
                {
                    if (Use(p.Game, here)) GoBack(null);
                    else if (_spent >= Config.StepSeconds) GoBack(NoClick);
                    return null;
                }
                // Also after a wheel that stopped half way: go back up before giving up.
                _scrolled = true;
                if (Input.Wheel(p.Game, view.Grid, -Config.ScrollNotches)) Next(Step.Find);
                else if (_spent >= Config.StepSeconds) GoBack("เลื่อนช่องเก็บของไม่ได้");
                return null;

            case Step.Find:
                if (view.Item is { } at && Use(p.Game, at)) GoBack(null);
                else if (_spent >= Config.StepSeconds) GoBack(view.Item is null ? $"หา{item}ในช่องเก็บของไม่เจอ" : NoClick);
                return null;

            default:
                return Back(p, view);
        }
    }

    string NoClick => _refused ? "สลับไปหน้าเกมไม่ได้" : $"กด{itemShort}ไม่ได้ (มีหน้าต่างอื่นบัง)";

    bool Use(IntPtr game, Point at)
    {
        _refused = !Input.Activate(game);
        if (_refused) return false;
        var time = Clock();
        if (!Input.DoubleClick(game, at)) return false;
        _clickedAt = UsedAt = time;
        Log("click", ("x", at.X), ("y", at.Y), ("scrolled", _scrolled));
        return true;
    }

    /// <summary>Scroll to the top until the guns are in view (nothing to do when they never left it), then
    /// judge the buff.</summary>
    WatchEvent? Back(in BuffPoll p, CardView view)
    {
        bool top = view.GunsVisible && (_upTries > 0 || !_scrolled);
        if (!top && _upTries < Config.ScrollTries)
        {
            // The first scroll at once, another one when two polls later the guns are still not there.
            if ((_upTries == 0 || ++_upPolls > 2) && view.Visible && Input.Wheel(p.Game, view.Grid, Config.ScrollNotches))
            {
                _upTries++;
                _upPolls = 0;
            }
            if (_spent < Config.StepSeconds * Config.ScrollTries) return null;
        }
        else if (!top && ++_upPolls <= 2) return null;

        if (_cancelled)
        {
            Queue.Release(this);
            if (!On) Status = "ปิด";
            Log("cancelled", ("guns_visible", top));
            return null;
        }
        string note = top ? "" : " (เลื่อนช่องเก็บของกลับบนสุดไม่ได้)";
        if (_clickedAt is not { } clicked) return Failed(_problem + note, p.Now, wait: true);
        double since = (p.Now - clicked).TotalSeconds;
        if (p.Present) return Done(p.Now, note, ("guns_visible", top), ("verify_s", Math.Round(since, 1)));
        return since >= Config.VerifySeconds ? Failed($"กด{itemShort}แล้วแต่บัพไม่ขึ้น" + note, p.Now, wait: true) : null;
    }

    void Next(Step step)
    {
        _step = step;
        _spent = 0;
    }

    void GoBack(string? problem)
    {
        _problem = problem;
        _upTries = _upPolls = 0;
        Next(Step.Back);
    }

    /// <summary>Switched off half way: only the way back to the top of the grid is still done.</summary>
    protected override void SwitchedOff()
    {
        if (_cancelled) return;
        if (_step == Step.Open) { Queue.Release(this); return; }
        _cancelled = true;
        if (_step == Step.Find) GoBack(null);
    }
}

/// <summary>
/// Owner-only "กดบัพมอน 300 ตัวอัตโนมัติ": when the buff is gone AND no kill counter panel is on screen (it
/// exists only while a card is in use), uses the บัพมอน card at the bottom of the inventory.
/// </summary>
public sealed class MonsterBuffMode(AutoBuffConfig config, IGunInput input, OwnerActionQueue queue, Func<DateTime>? clock = null)
    : InventoryBuffMode(config, input, queue, AlertIds.AutoExpCard, config.ExpDoneMessage, config.ExpFailedMessage,
        visibleFirst: false, "การ์ดบัพมอน", "การ์ด", "กำลังกดบัพ...", clock)
{
    /// <summary>One poll. <paramref name="panelGone"/>: no kill panel for its AbsentSeconds (tooltip text over
    /// it is not "gone").</summary>
    public WatchEvent? Update(in BuffPoll p, bool panelGone, Func<CardView> look) => Run(p, panelGone ? null : "รอยิงครบ", look);

    public bool WantsInput(in BuffPoll p, bool panelGone) => WantsInput(p) && (panelGone || Running);
}

/// <summary>
/// Owner-only "เติมใบฟ้าอัตโนมัติ": the ใบฟ้า buff gone (same wait as its alert) -> double-click any ใบฟ้า item in
/// the inventory. The item ("Power Leveling Set") is worn, not used: its item bar key does nothing in the game.
/// </summary>
public sealed class BlueCardMode(AutoBuffConfig config, IGunInput input, OwnerActionQueue queue, Func<DateTime>? clock = null)
    : InventoryBuffMode(config, input, queue, AlertIds.AutoBlueCard, config.BlueDoneMessage, config.BlueFailedMessage,
        visibleFirst: true, "ใบฟ้า", "ใบฟ้า", "กำลังเติม...", clock)
{
    public WatchEvent? Update(in BuffPoll p, Func<CardView> look) => Run(p, null, look);
}
