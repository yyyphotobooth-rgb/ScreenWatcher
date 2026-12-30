using System.Drawing;
using ScreenWatcher.Detection;
using ScreenWatcher.GunSwap;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.Tests;

/// <summary>Owner-only popup closer: the readers on real frames, and the three modes together on real pictures.
/// The input layer is always faked here: no test sends real input.</summary>
public class PopupTests
{
    const string F = "field-2026-12-30/";
    static readonly Config.WatcherConfig W = TestData.Config;
    static readonly IntPtr Game = 1;
    static readonly DateTime T0 = new(2026, 12, 30, 13, 0, 0);
    static readonly DeathFrameAnalyzer Death = new(W.Death, W.Popup);

    static Frame Load(string file) => TestData.ClientFrame(file, 0, 0, 1920, 1080);

    /// <summary>The lossless crop of the second field popup on its (JPEG) frame.</summary>
    static Frame Native()
    {
        using var full = new Bitmap(Path.Combine(TestData.SamplesDir, F + "144042_813_gunSwap_full.jpg"));
        using var crop = new Bitmap(Path.Combine(TestData.SamplesDir, F + "144042_813_gunSwap_crop.png"));
        using var b = new Bitmap(full);
        using (var g = Graphics.FromImage(b)) g.DrawImage(crop, new Rectangle(769, 286, crop.Width, crop.Height));
        return Frame.FromBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
    }

    static PopupView? Read(Frame f, HudScale? scale = null) => new PopupReader(W.Popup, W.Death.Dialog).Read(f, scale ?? HudScale.One);

    // ---------------------------------------------------------------- pictures

    public static TheoryData<string, int> Popups => new()
    {
        { F + "132543_819_gunSwap_full.jpg", 564 },
        { F + "144042_813_gunSwap_full.jpg", 564 },
        { F + "221906_339_expStall_full.jpg", 564 },     // same invitation, no cross-hair
        { F + "004216_340_unreadable_full.jpg", 556 },   // one line of text, cursor over the ✓, open cross-hair
        { F + "163242_437_death_full.jpg", 564 },        // invitation over the auction window (dims the gauge: a false death alert)
    };

    [Theory, MemberData(nameof(Popups))]
    public void FindsTheCloseButton(string file, int y)
    {
        var p = Assert.NotNull(Read(Load(file)));
        Assert.InRange(p.Close.X, 976, 978);
        Assert.InRange(p.Close.Y, y - 1, y + 2);
        Assert.Equal(PopupKind.Other, p.Kind);
    }

    [Fact]
    public void FindsItOnNativePixels() => Assert.Equal(PopupKind.Other, Assert.NotNull(Read(Native())).Kind);

    public static TheoryData<string, int, int, int, int> Dead => new()
    {
        { "{27ADEBFE-44BC-48BA-913A-ADCC93EBA911}.png", 1, 37, 1024, 768 },
        { "{A8F5B88E-6719-4E06-945C-9B09AE522E1B}.png", 2, 40, 1024, 768 },
        { F + "115154_560_death_full.jpg", 0, 0, 1920, 1080 },
        { F + "162856_444_death_full.jpg", 0, 0, 1920, 1080 },
    };

    /// <summary>Whatever the gauge says: the dialog's own text is enough.</summary>
    [Theory, MemberData(nameof(Dead))]
    public void DeathDialogIsNeverAnotherPopup(string file, int x, int y, int w, int h) =>
        Assert.Equal(PopupKind.Death, Assert.NotNull(Read(TestData.ClientFrame(file, x, y, w, h))).Kind);

    [Fact]
    public void StretchedHudHasNoPopups() => Assert.Null(Read(HudTestData.Dead1920x1440.Load(), HudTestData.Dead1920x1440.Scale));

    [Fact]
    public void NothingOnFramesWithoutAPopup()
    {
        foreach (var s in new[] { HudTestData.Alive1920, HudTestData.SmallB, HudTestData.SmallC, HudTestData.Live1, HudTestData.MissileEmpty })
            Assert.Null(Read(s.Load(), s.Scale));
        foreach (string f in new[] { "from-chat/inventory_gunA_0946.png", "from-chat/inventory_bottom_hotbar_1920x1080.png", F + "145226_820_autoBlueCard_full.jpg" })
            Assert.Null(Read(Load(f)));
    }

    // ---------------------------------------------------------------- all modes on real pictures

    sealed class FakeInput : IGunInput
    {
        public bool Foreground = true, Busy;
        public readonly List<(string What, Point At)> Sent = [];
        public Action<string>? OnSent;
        bool Send(string what, Point at = default) { Sent.Add((what, at)); OnSent?.Invoke(what); return true; }
        public bool IsForeground(IntPtr game) => Foreground;
        public bool UserBusy() => Busy;
        public bool DoubleClick(IntPtr game, Point client) => Foreground && Send("double", client);
        public bool Click(IntPtr game, Point client) => Foreground && Send("x", client);
        public bool PressInventoryKey(IntPtr game) => Foreground && Send("i");
        public bool Wheel(IntPtr game, Point client, int notches) => Foreground && Send(notches < 0 ? "down" : "up");
        public string[] What => [.. Sent.Select(s => s.What)];
    }

    sealed class Sim
    {
        public readonly FakeInput Input = new();
        public readonly OwnerModes Modes;
        public readonly List<string> Said = [], Journal = [];
        public DateTime Now = T0;
        public Frame Frame;
        public bool DeathActive, BluePresent = true, ExpPresent = true;

        public Sim(Frame frame)
        {
            Frame = frame;
            Modes = new OwnerModes(W, Input, () => Now);
            Modes.Popup.Logged += (n, _) => Journal.Add(n);
        }

        public void Poll(int n = 1)
        {
            for (int i = 0; i < n; i++, Now = Now.AddSeconds(1))
            {
                int before = Input.Sent.Count;
                var o = Death.Analyze(Frame, HudScale.One);
                if (!Modes.GunSwap.ClickIfDue(Game))
                    Modes.Process(Frame, HudScale.One, new OwnerPoll(Now, Game, o, DeathActive, true, BluePresent, !BluePresent, ExpPresent, !ExpPresent, true),
                        e => { if (e is not null) Said.Add(e.Message); });
                Assert.InRange(Input.Sent.Count - before, 0, 1);   // never two inputs on one poll
            }
        }
    }

    static readonly Frame Open = Load(F + "145226_820_autoBlueCard_full.jpg");   // yellow equipped, inventory open, no popup

    /// <summary>The two incidents: popup over the guns when the swap is due -> one ✕, then the swap itself.</summary>
    [Theory]
    [InlineData("132543_819_gunSwap_full.jpg", F + "145226_820_autoBlueCard_full.jpg", "from-chat/inventory_gunB_0947.png", 40)]   // yellow equipped, 50 s
    [InlineData("144042_813_gunSwap_full.jpg", "from-chat/inventory_gunB_0947.png", F + "145226_820_autoBlueCard_full.jpg", 12)]     // blue equipped, 21 s
    public void FieldPopupIsClosedOnceAndTheSwapGoesOn(string file, string before, string after, int polls)
    {
        Frame popup = Load(F + file), open = Load(before), swapped = Load(after);
        var s = new Sim(open);
        s.Modes.GunSwap.On = true;
        s.Input.OnSent = what => { s.Frame = what == "x" ? open : swapped; };
        s.Modes.GunSwap.Logged += (n, _) => s.Journal.Add(n);
        s.Poll(polls);
        Assert.Empty(s.Input.Sent);
        s.Frame = popup;
        s.Poll(15);
        Assert.Equal(["x", "double"], s.Input.What);
        Assert.Contains("swap", s.Journal);
        Assert.DoesNotContain("failed", s.Journal);
        Assert.InRange(s.Input.Sent[0].At.X, 976, 978);
        Assert.InRange(s.Input.Sent[0].At.Y, 563, 566);
        Assert.True(s.Modes.GunSwap.On);
        Assert.Empty(s.Said);
        Assert.Contains("popup_closed", s.Journal);
        Assert.DoesNotContain("popup_stays", s.Journal);
    }

    [Fact]
    public void PopupIsLeftAloneWhileNothingIsDue()
    {
        var s = new Sim(Open);
        s.Modes.GunSwap.On = true;
        s.Poll(3);
        s.Frame = Load(F + "132543_819_gunSwap_full.jpg");     // yellow: due 50 s after the start
        s.Poll(40);
        Assert.Empty(s.Input.Sent);
        s.Poll(10);
        Assert.Equal("x", s.Input.What[0]);
    }

    [Fact]
    public void PopupIsNeverClickedWithAllModesOff()
    {
        var s = new Sim(Native());
        s.Poll(100);
        Assert.Empty(s.Input.Sent);
    }

    /// <summary>A click without effect is not repeated on the same popup; the swap then reports its problem.</summary>
    [Fact]
    public void PopupThatStaysGetsOneClickOnly()
    {
        var s = new Sim(Load(F + "132543_819_gunSwap_full.jpg"));
        s.Modes.GunSwap.On = true;
        s.Poll(200);
        Assert.Equal(["x"], s.Input.What);
        Assert.Single(s.Journal, j => j == "popup_stays");
        Assert.Equal("เปลี่ยนปืนอัตโนมัติมีปัญหา: หาปืนอีกกระบอกไม่เจอ", Assert.Single(s.Said));
        Assert.True(s.Modes.GunSwap.On);
    }

    [Fact]
    public void ANewPopupLaterIsClickedAgain()
    {
        var popup = Load(F + "132543_819_gunSwap_full.jpg");
        var s = new Sim(popup);
        s.Input.OnSent = what => { if (what == "x") s.Frame = Open; };
        s.Modes.GunSwap.On = true;
        s.Poll(10);
        s.Frame = popup;
        s.Poll(60);
        Assert.Equal(2, s.Input.What.Count(w => w == "x"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void NoClickWhenTheGameCannotBeBroughtForwardOrTheUserHoldsAButton(bool background, bool busy)
    {
        var s = new Sim(Native());
        s.Input.Foreground = !background;
        s.Input.Busy = busy;
        s.Modes.GunSwap.On = true;
        s.BluePresent = s.ExpPresent = false;
        foreach (var m in s.Modes.BuffModes) m.On = true;
        s.Poll(100);
        Assert.Empty(s.Input.Sent);
    }

    /// <summary>Death dialog on screen: nothing at all is sent, also when the gauge check fails to see the death.</summary>
    [Theory]
    [InlineData("115154_560_death_full.jpg", false)]
    [InlineData("162856_444_death_full.jpg", false)]
    [InlineData("115154_560_death_full.jpg", true)]
    [InlineData("162856_444_death_full.jpg", true)]
    [InlineData("163242_437_death_full.jpg", false)]   // not a death, but the gauge looks dead: wait
    public void DeathDialogIsNeverClicked(string file, bool deathActive)
    {
        var s = new Sim(Open);
        s.Modes.GunSwap.On = true;
        foreach (var m in s.Modes.BuffModes) m.On = true;
        s.Poll(20);
        s.DeathActive = deathActive;
        s.BluePresent = s.ExpPresent = false;
        s.Frame = Load(F + file);
        s.Poll(300);
        Assert.Empty(s.Input.Sent);
        Assert.Empty(s.Said);
        Assert.True(s.Modes.GunSwap.On);
    }

    [Fact]
    public void DeathDialogIsNotClickedEvenWithAFilledGauge()
    {
        var frame = Load(F + "115154_560_death_full.jpg");
        var view = Read(frame);
        Assert.Equal(PopupKind.Death, view!.Value.Kind);
        var input = new FakeInput();
        var closer = new PopupCloser(W.Popup, input, new OwnerActionQueue(), () => T0);
        for (int i = 0; i < 60; i++) Assert.False(closer.Process(view, T0.AddSeconds(i), Game, asker: this, alive: true));
        for (int i = 60; i < 120; i++) Assert.False(closer.Process(view.Value with { Kind = PopupKind.Unreadable }, T0.AddSeconds(i), Game, asker: this, alive: true));
        for (int i = 120; i < 180; i++) Assert.False(closer.Process(view.Value with { Kind = PopupKind.Other }, T0.AddSeconds(i), Game, asker: this, alive: false));
        Assert.Empty(input.Sent);
    }

    /// <summary>A popup in the middle of a buff mode's steps: the queue is lent for the ✕ and handed back.</summary>
    [Fact]
    public void QueueIsLentAndHandedBack()
    {
        var q = new OwnerActionQueue();
        object mode = "mode", swap = "swap", popup = "popup";
        Assert.True(q.TryStart(mode, T0));
        Assert.False(q.TryInterrupt(popup, swap));       // held by a mode that did not ask
        Assert.True(q.TryInterrupt(popup, mode));
        Assert.True(q.BusyFor(mode));
        Assert.False(q.TryStart(swap, T0));
        Assert.False(q.TryStart(mode, T0));
        q.Release(popup);
        Assert.True(q.Holds(mode));
        q.Release(mode);
        Assert.False(q.BusyFor(popup));

        Assert.True(q.TryStart(mode, T0.AddSeconds(9)));
        Assert.True(q.TryInterrupt(popup, mode));
        q.Release(mode);                                 // switched off meanwhile
        q.Release(popup);
        Assert.False(q.BusyFor(swap));
    }

    /// <summary>Popup appears while ใบฟ้า searches the grid: closed, then the item is used, then the swap runs on.</summary>
    [Fact]
    public void PopupInTheMiddleOfAnotherModesAction()
    {
        var popup = Load(F + "132543_819_gunSwap_full.jpg");
        var s = new Sim(Open);
        s.Modes.GunSwap.On = s.Modes.BuffModes[0].On = true;     // บัพมอน: starts with the wheel
        s.Input.OnSent = what =>
        {
            if (what == "down") s.Frame = popup;
            if (what == "x") s.Frame = Open;
        };
        s.Poll(15);
        s.ExpPresent = false;
        s.Poll(5);
        Assert.Equal(["down", "x"], s.Input.What);
        s.Poll(15);
        Assert.Equal(["down", "x", "up"], s.Input.What.Take(3));  // no card on that page: back up, nothing in between
        Assert.Equal(["กดบัพมอน 300 ตัวไม่สำเร็จ: หาการ์ดบัพมอนในช่องเก็บของไม่เจอ"], s.Said);
        s.Poll(20);
        Assert.Contains("double", s.Input.What.Skip(3));
    }

    /// <summary>Dead with the swap overdue: waits without counting failures and goes on after the respawn.</summary>
    [Fact]
    public void DeathOnlyPausesTheGunSwap()
    {
        var s = new Sim(Open);
        s.Modes.GunSwap.On = true;
        s.Poll(30);
        s.Frame = Load(F + "115154_560_death_full.jpg");
        s.Poll(200);
        Assert.Empty(s.Input.Sent);
        Assert.Empty(s.Said);
        s.Frame = Open;
        s.Poll(3);
        Assert.Equal("double", s.Input.What[0]);
    }

    [Fact]
    public void AfterTheGameWasGoneTheSwapWaitsUntilItIsReady()
    {
        var s = new Sim(Open);
        s.Modes.GunSwap.On = s.Modes.BuffModes[0].On = true;
        s.Poll(5);
        s.Modes.GameGone();
        Assert.True(s.Modes.GunSwap.On);
        Assert.False(s.Modes.BuffModes[0].On);
        s.Poll(9);
        Assert.Equal(GunSwapper.WaitGame, s.Modes.GunSwap.Status);
        s.Poll(65);
        Assert.Contains("double", s.Input.What);
    }
}
