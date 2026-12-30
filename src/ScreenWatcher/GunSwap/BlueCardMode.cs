using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Detection.Hud;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.GunSwap;

/// <summary>
/// Owner-only "เติมใบฟ้าอัตโนมัติ": the ใบฟ้า buff gone (same wait as its alert) -> press the key of the first
/// item bar slot, left to right, that shows the ใบฟ้า icon, and check that the buff comes back within
/// VerifySeconds. Only the item bar is looked at, never the inventory.
/// </summary>
public sealed class BlueCardMode(AutoBuffConfig config, IGunInput input, OwnerActionQueue queue, Func<DateTime>? clock = null)
    : BuffMode(config, input, queue, AlertIds.AutoBlueCard, config.BlueDoneMessage, config.BlueFailedMessage, clock)
{
    int _slot;
    DateTime? _noneSince;

    /// <summary>The key printed on a slot (0-based): 1..9, then 0.</summary>
    public static string Key(int slot) => ((slot + 1) % 10).ToString();

    /// <summary>One poll. <paramref name="firstSlot"/>: first slot with the icon, null = none; read only when needed.</summary>
    public WatchEvent? Update(in BuffPoll p, Func<int?> firstSlot)
    {
        if (!Begin()) return null;
        if (Running)
        {
            if (p.Present) return Done(p.Now, Key(_slot), "", ("slot", _slot + 1), ("verify_s", Math.Round((p.Now - UsedAt).TotalSeconds, 1)));
            if ((p.Now - UsedAt).TotalSeconds < Config.VerifySeconds) return null;
            return Failed($"กดช่อง {Key(_slot)} แล้วแต่บัพไม่ขึ้น", p.Now, wait: true);
        }
        if (!MayStart(p)) { _noneSince = null; return null; }
        if (firstSlot() is not { } slot)
        {
            // A tooltip or window may cover the slot for a moment.
            Status = "ไม่มีใบฟ้าในช่อง";
            _noneSince ??= p.Now;
            return (p.Now - _noneSince.Value).TotalSeconds >= Config.NoneSeconds ? Failed("ไม่มีใบฟ้าในช่องไอเทม", p.Now, wait: false) : null;
        }
        _noneSince = null;
        if (!Queue.TryStart(this, p.Now)) { Status = WaitQueue; return null; }
        var at = Clock();
        if (!Input.PressSlotKey(p.Game, slot)) { Queue.Release(this); return null; }   // the next poll tries again
        (UsedAt, _slot) = (at, slot);
        Status = $"กดช่อง {Key(slot)}...";
        Log("press", ("slot", slot + 1));
        return null;
    }

    protected override void Restarted() => _noneSince = null;
}

/// <summary>Finds the ใบฟ้า icon on the item bar with the item reader's own icon matching.</summary>
public sealed class BlueCardSlots(WatcherConfig config, IconSet icons)
{
    readonly ItemBarReader _reader = new(config.Items with
    {
        Items = [new ItemDef(AlertIds.AutoBlueCard, "ใบฟ้า", "", 0, [config.AutoBuff.BlueIcon])],
    }, icons);
    readonly ItemBarReading _reading = new();

    /// <summary>First slot (0-based, left to right) showing the icon; null: none.</summary>
    public int? First(Frame frame, HudScale scale)
    {
        _reader.Read(frame, scale, _reading);
        return _reading.Found.Count > 0 ? _reading.Found[0].Slot : null;
    }
}
