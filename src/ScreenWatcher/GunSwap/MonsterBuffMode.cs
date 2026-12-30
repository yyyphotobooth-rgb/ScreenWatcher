using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;

namespace ScreenWatcher.GunSwap;

/// <summary>What the card mode needs of the inventory. <c>Card</c>: where to double-click the บัพมอน card
/// (null: not in view). <c>Grid</c>: a point over the item grid for the wheel.</summary>
public readonly record struct CardView(bool Visible, bool GunsVisible, Point? Card, Point Grid);

/// <summary>
/// Owner-only "กดบัพมอน 300 ตัวอัตโนมัติ": when the buff is gone AND no kill counter panel is on screen (it
/// exists only while a card is in use), opens the inventory if needed, scrolls its grid to the bottom,
/// double-clicks the card found by its picture, scrolls back to the top until both guns are in view again
/// (the gun swap needs them) and checks that the buff came back. One step per poll, holding the queue
/// from the first input to the end. Whatever goes wrong after scrolling down, it scrolls back up.
/// </summary>
public sealed class MonsterBuffMode(AutoBuffConfig config, IGunInput input, OwnerActionQueue queue, Func<DateTime>? clock = null)
    : BuffMode(config, input, queue, AlertIds.AutoExpCard, config.ExpDoneMessage, config.ExpFailedMessage, clock)
{
    enum Step { Open, Find, Back }

    Step _step;
    bool _keyPressed, _cancelled;
    int _hidden, _upTries, _upPolls;
    double _spent;               // seconds of this step in which input was possible
    DateTime _lastPoll;
    DateTime? _clickedAt;
    string? _problem;

    /// <summary>One poll. <paramref name="panelGone"/>: no kill panel for its AbsentSeconds (tooltip text over
    /// it is not "gone"). <paramref name="look"/>: reads the inventory, called only when needed.</summary>
    public WatchEvent? Update(in BuffPoll p, bool panelGone, Func<CardView> look)
    {
        if (!Begin()) return null;
        if (!Running)
        {
            if (!MayStart(p)) return null;
            if (!panelGone) { Status = "รอยิงครบ"; return null; }
            if (!Queue.TryStart(this, p.Now)) { Status = WaitQueue; return null; }
            _step = Step.Open;
            _keyPressed = _cancelled = false;
            _hidden = 0;
            _spent = 0;
            _clickedAt = null;
            _problem = null;
            _lastPoll = p.Now;
            Log("start");
        }

        // Time with the game behind another window or a button held by the user does not count.
        bool free = Input.IsForeground(p.Game) && !Input.UserBusy();
        if (free) _spent += Math.Clamp((p.Now - _lastPoll).TotalSeconds, 0, 2);
        _lastPoll = p.Now;
        if (!free) { Status = Input.IsForeground(p.Game) ? WaitRelease : GunSwapper.WaitForeground; return null; }

        Status = "กำลังกดบัพ...";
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
                // Also after a wheel that stopped half way: go back up before giving up.
                if (Input.Wheel(p.Game, view.Grid, -Config.ScrollNotches)) Next(Step.Find);
                else if (_spent >= Config.StepSeconds) GoBack("เลื่อนช่องเก็บของไม่ได้");
                return null;

            case Step.Find:
                if (view.Card is { } card)
                {
                    var at = Clock();
                    if (Input.DoubleClick(p.Game, card))
                    {
                        _clickedAt = UsedAt = at;
                        Log("click", ("x", card.X), ("y", card.Y));
                        GoBack(null);
                        return null;
                    }
                }
                if (_spent >= Config.StepSeconds) GoBack(view.Card is null ? "หาการ์ดบัพมอนในช่องเก็บของไม่เจอ" : "กดการ์ดไม่ได้ (มีหน้าต่างอื่นบัง)");
                return null;

            default:
                return Back(p, view);
        }
    }

    /// <summary>Scroll to the top until the guns are in view, then judge the buff.</summary>
    WatchEvent? Back(in BuffPoll p, CardView view)
    {
        bool top = view.GunsVisible && _upTries > 0;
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
        if (p.Present) return Done(p.Now, null, note, ("guns_visible", top), ("verify_s", Math.Round(since, 1)));
        return since >= Config.VerifySeconds ? Failed("กดการ์ดแล้วแต่บัพไม่ขึ้น" + note, p.Now, wait: true) : null;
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
