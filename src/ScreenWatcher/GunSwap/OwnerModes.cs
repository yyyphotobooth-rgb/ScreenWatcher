using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.GunSwap;

/// <summary>What the watcher knows on one normal poll. <c>Death</c>: this frame; <c>DeathActive</c>: from a
/// detected death until HP is seen again; <c>BarSeen</c>: the item bar is on screen.</summary>
public readonly record struct OwnerPoll(DateTime Now, IntPtr Game, DeathObservation Death, bool DeathActive, bool BarSeen,
    bool BluePresent, bool BlueGone, bool ExpPresent, bool ExpGone, bool PanelGone);

/// <summary>
/// The owner-only modes together: gun swap, ใบฟ้า, บัพมอน and the popup closer on one queue. Exists only with
/// the owner flag. The popup is dealt with first, so at most one of them sends input on a poll.
/// </summary>
public sealed class OwnerModes
{
    readonly WatcherConfig _config;
    readonly PopupReader _popups;
    readonly InventoryReader _items;
    readonly BlueCardMode _blue;
    readonly MonsterBuffMode _exp;
    DateTime? _readySince;   // item bar on screen and ship alive since then

    public OwnerModes(WatcherConfig config, IGunInput input, Func<DateTime>? clock = null)
    {
        _config = config;
        Queue = new OwnerActionQueue();
        GunSwap = new GunSwapper(config.GunSwap, input, clock, Queue);
        _blue = new BlueCardMode(config.AutoBuff, input, Queue, clock);
        _exp = new MonsterBuffMode(config.AutoBuff, input, Queue, clock);
        Popup = new PopupCloser(config.Popup, input, Queue, clock);
        _popups = new PopupReader(config.Popup, config.Death.Dialog);
        _items = new InventoryReader(config.GunSwap, config.AutoBuff);
        BuffModes = [_exp, _blue];
    }

    public OwnerActionQueue Queue { get; }
    public GunSwapper GunSwap { get; }
    public PopupCloser Popup { get; }
    public IReadOnlyList<BuffMode> BuffModes { get; }

    /// <summary>One normal poll. Raises what is to be reported.</summary>
    public void Process(Frame frame, HudScale scale, in OwnerPoll p, Action<WatchEvent?> raise)
    {
        bool dead = p.DeathActive || p.Death.GaugeDead;
        if (dead || !p.BarSeen) _readySince = null;
        else _readySince ??= p.Now;
        bool ready = _readySince is { } r && (p.Now - r).TotalSeconds >= _config.AutoBuff.ReadySeconds;
        if (ready) GunSwap.GameReady();

        var blue = new BuffPoll(p.Now, p.Game, p.BluePresent, p.BlueGone, ready, !dead);
        var exp = new BuffPoll(p.Now, p.Game, p.ExpPresent, p.ExpGone, ready, !dead);
        if (dead) GunSwap.Suspend("รอยานเกิดใหม่");
        else
        {
            object? asker = _exp.WantsInput(exp, p.PanelGone) ? _exp : _blue.WantsInput(blue) ? _blue : GunSwap.WantsInput(p.Now) ? GunSwap : null;
            bool on = GunSwap.On || _blue.On || _exp.On;
            if (Popup.Process(on ? _popups.Read(frame, scale) : null, p.Now, p.Game, asker, alive: p.Death.HpFilled))
            {
                GunSwap.Suspend("ปิดป๊อปอัป");
                return;
            }
            raise(GunSwap.Process(frame, scale, p.Now, p.Game));
        }
        raise(WithPicture(_blue.Update(blue, () => Look(card: false))));
        raise(WithPicture(_exp.Update(exp, p.PanelGone, () => Look(card: true))));

        CardView Look(bool card)
        {
            var v = _items.Read(frame, scale);
            var item = !v.Visible ? null : card ? _items.FindCard(frame) : _items.FindBlueItem(frame);
            return new CardView(v.Visible, v.Equipped != Gun.Unknown && v.OtherAt is not null, item, v.Grid);
        }
        WatchEvent? WithPicture(WatchEvent? e) => e is null ? null : e with { Crop = new Rectangle(0, 0, frame.Width, frame.Height) };
    }

    /// <summary>No usable frame.</summary>
    public void Interrupt()
    {
        GunSwap.Interrupt();
        _readySince = null;
    }

    /// <summary>The game window is gone: the buff modes go off, the gun swap waits for the game to be back.</summary>
    public void GameGone()
    {
        Popup.Reset();
        GunSwap.GameGone();
        foreach (var m in BuffModes) m.GameGone();
        _readySince = null;
    }
}
