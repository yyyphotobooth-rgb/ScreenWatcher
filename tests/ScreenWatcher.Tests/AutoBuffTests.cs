using System.Drawing;
using System.Text.Json;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Detection.Hud;
using ScreenWatcher.GunSwap;
using ScreenWatcher.Imaging;
using ScreenWatcher.UI;

namespace ScreenWatcher.Tests;

/// <summary>Owner-only "เติมใบฟ้าอัตโนมัติ" and "กดบัพมอน 300 ตัวอัตโนมัติ", and the queue they share with the
/// gun swap. The input layer is always faked here: no test sends real input.</summary>
public class AutoBuffTests
{
    const string Bottom = "from-chat/inventory_bottom_hotbar_1920x1080.png", Top = "from-chat/inventory_gunA_0946.png";
    static readonly WatcherConfig W = TestData.Config;
    static readonly AutoBuffConfig C = W.AutoBuff;
    static readonly IntPtr Game = 1;
    static readonly DateTime T0 = new(2026, 12, 30, 18, 0, 0);
    static readonly Point Grid = new(955, 640), CardAt = new(846, 711), BlueAt = new(1038, 647);

    static Frame Edited(string file, Action<Graphics, Bitmap>? edit = null)
    {
        using var b = new Bitmap(Path.Combine(TestData.SamplesDir, file));
        if (edit is not null) using (var g = Graphics.FromImage(b)) edit(g, b);
        return Frame.FromBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
    }

    // ---------------------------------------------------------------- pictures (the owner's sample)

    /// <summary>Any ใบฟ้า item in the grid, never the worn one (right column) or those on the item bar.</summary>
    [Theory]
    [InlineData(Bottom, 910, 615)]                                              // cross-hair over some of them
    [InlineData(Top, 561, 646)]
    [InlineData("field-2026-12-30/145226_820_autoBlueCard_full.jpg", 1038, 647)]    // the frame of the failed key press
    public void BlueItemIsFoundInTheGrid(string file, int x, int y)
    {
        var reader = new InventoryReader(W.GunSwap, C);
        var frame = Edited(file);
        Assert.True(reader.Read(frame, HudScale.One).Visible);
        Assert.Equal(new Point(x, y), reader.FindBlueItem(frame));
    }

    [Fact]
    public void NoBlueItemWithoutOneInTheGrid()
    {
        var reader = new InventoryReader(W.GunSwap, C);
        // Rows 4 to 6 of this sample hold all of them.
        var frame = Edited(Top, (g, _) => g.FillRectangle(Brushes.Black, 412, 636, 322, 94));
        Assert.True(reader.Read(frame, HudScale.One).Visible);
        Assert.Null(reader.FindBlueItem(frame));
    }

    [Fact]
    public void CardIsFoundAtTheBottomAndNotAtTheTop()
    {
        var reader = new InventoryReader(W.GunSwap, C);
        var frame = Edited(Bottom);
        var v = reader.Read(frame, HudScale.One);
        Assert.True(v.Visible);
        Assert.Null(v.OtherAt);                                   // the guns are scrolled away
        Assert.Equal(CardAt, reader.FindCard(frame));             // bottom row, 2nd slot
        Assert.True(v.Window.Contains(v.Grid));
        frame = Edited(Top);
        v = reader.Read(frame, HudScale.One);
        Assert.NotNull(v.OtherAt);
        Assert.Null(reader.FindCard(frame));
        Assert.Null(reader.FindCard(Edited(Top, (g, _) => g.Clear(Color.Black))));
    }

    // ---------------------------------------------------------------- pretend game

    sealed class FakeInput : IGunInput
    {
        public bool Foreground = true, Busy, WheelWorks = true;
        public readonly List<string> Sent = [];
        public Action<string>? OnSent;
        bool Send(string what) { Sent.Add(what); OnSent?.Invoke(what); return true; }
        public bool IsForeground(IntPtr game) => Foreground;
        public bool UserBusy() => Busy;
        public bool DoubleClick(IntPtr game, Point client) => Send(client == CardAt ? "card" : client == BlueAt ? "blue" : "gun");
        public bool Click(IntPtr game, Point client) => Send("x");
        public bool PressInventoryKey(IntPtr game) => Send("i");
        public bool Wheel(IntPtr game, Point client, int notches)
        {
            Assert.Equal(Grid, client);
            return WheelWorks && Send(notches < 0 ? "down" : "up");
        }
    }

    /// <summary>Both modes and the gun swap on one queue, one poll per second, on a fake clock.</summary>
    sealed class Sim
    {
        public readonly FakeInput Input = new();
        public readonly OwnerActionQueue Queue = new();
        public readonly BlueCardMode Blue;
        public readonly MonsterBuffMode Exp;
        public readonly GunSwapper Swapper;
        public readonly List<(double At, string Text)> Messages = [];
        public readonly List<(double At, string What)> Log = [];
        public DateTime Now = T0;
        public bool BluePresent = true, ExpPresent = true, Ready = true, PanelGone = true;
        /// <summary>Number of ใบฟ้า items on the first and on the last page of the grid.</summary>
        public int BlueTop = 3, BlueBottom;
        public bool Open = true, AtTop = true, CardThere = true, CardWorks = true, ItemWorks = true, UpWorks = true;
        public Gun Equipped = Gun.Blue;

        public Sim()
        {
            Blue = new BlueCardMode(C, Input, Queue, () => Now);
            Exp = new MonsterBuffMode(C, Input, Queue, () => Now);
            Swapper = new GunSwapper(W.GunSwap, Input, () => Now, Queue);
            Input.OnSent = what =>
            {
                Log.Add(((Now - T0).TotalSeconds, what));
                if (what == "i") { Open = !Open; AtTop = true; }
                if (what == "down") AtTop = false;
                if (what == "up" && UpWorks) AtTop = true;
                if (what == "gun") Equipped = Equipped == Gun.Blue ? Gun.Yellow : Gun.Blue;
                if (what == "card" && CardWorks) ExpPresent = true;
                if (what == "blue") { if (AtTop) BlueTop--; else BlueBottom--; if (ItemWorks) BluePresent = true; }
            };
        }

        public void Poll(int n = 1)
        {
            for (int i = 0; i < n; i++, Now = Now.AddSeconds(1))
            {
                // One frame per poll, as captured before anything is sent.
                bool blue = BluePresent, exp = ExpPresent, open = Open, top = AtTop, card = CardThere;
                bool item = (top ? BlueTop : BlueBottom) > 0;
                var guns = open ? new InventoryView(true, Equipped, top ? new Point(466, 549) : null, default, Grid) : default;
                if (!Swapper.ClickIfDue(Game) && !Queue.BusyFor(Swapper)) Swapper.Update(guns, Now, Game, default);
                Note(Blue.Update(new(Now, Game, blue, !blue, Ready), () => new CardView(open, open && top, open && item ? BlueAt : null, Grid)));
                Note(Exp.Update(new(Now, Game, exp, !exp, Ready), PanelGone, () => new CardView(open, open && top, open && !top && card ? CardAt : null, Grid)));
            }
        }

        void Note(WatchEvent? e) { if (e is not null) Messages.Add(((Now - T0).TotalSeconds, e.Message)); }
        public string[] Texts => [.. Messages.Select(m => m.Text)];
    }

    // ---------------------------------------------------------------- ใบฟ้า

    [Fact]
    public void BlueItemOnTheVisiblePageIsUsedWithoutScrolling()
    {
        var s = new Sim();
        s.Blue.On = true;
        s.Poll(20);
        Assert.Empty(s.Input.Sent);
        s.BluePresent = false;
        s.Poll(10);
        Assert.Equal(["blue"], s.Input.Sent);
        Assert.Equal(["เติมใบฟ้าแล้ว"], s.Texts);
        Assert.Equal("มีบัพ", s.Blue.Status);
        Assert.False(s.Queue.Holds(s.Blue));
    }

    [Fact]
    public void BlueItemAtTheBottomIsUsedAndTheGridScrolledBack()
    {
        var s = new Sim { BlueTop = 0, BlueBottom = 1, BluePresent = false, Open = false };
        s.Blue.On = true;
        s.Poll(20);
        Assert.Equal(["i", "down", "blue", "up"], s.Input.Sent);
        Assert.True(s.AtTop);
        Assert.Equal(["เติมใบฟ้าแล้ว"], s.Texts);
    }

    /// <summary>The owner had scrolled down: used where it is seen, then back up to the guns.</summary>
    [Fact]
    public void VisiblePageThatIsNotTheTopIsScrolledBackToo()
    {
        var s = new Sim { BlueBottom = 1, BluePresent = false, AtTop = false };
        s.Blue.On = true;
        s.Poll(20);
        Assert.Equal(["blue", "up"], s.Input.Sent);
        Assert.Equal(["เติมใบฟ้าแล้ว"], s.Texts);
    }

    [Fact]
    public void NoBlueItemAnywhereIsReportedEvery30Minutes()
    {
        var s = new Sim { BlueTop = 0, BluePresent = false };
        s.Blue.On = true;
        s.Poll(1700);
        Assert.Equal(["down", "up"], s.Input.Sent);
        Assert.True(s.AtTop);
        Assert.Equal(["เติมใบฟ้าไม่สำเร็จ: หาใบฟ้าในช่องเก็บของไม่เจอ"], s.Texts);
        s.Poll(1850);
        Assert.Equal(2, s.Messages.Count);
        Assert.InRange(s.Messages[1].At - s.Messages[0].At, 1800, 1815);
        s.BlueTop = 1;
        s.Poll(1850);
        Assert.Equal("เติมใบฟ้าแล้ว", s.Texts[^1]);
        Assert.Equal(3, s.Messages.Count);
    }

    [Fact]
    public void BlueItemWithoutABuffIsAFailureAndTheNextTryIs30MinutesLater()
    {
        var s = new Sim { ItemWorks = false, BluePresent = false };
        s.Blue.On = true;
        s.Poll(1700);
        Assert.Equal(["blue"], s.Input.Sent);                   // no second item burnt
        Assert.Equal(["เติมใบฟ้าไม่สำเร็จ: กดใบฟ้าแล้วแต่บัพไม่ขึ้น"], s.Texts);
        s.Poll(200);
        Assert.Equal(["blue", "blue"], s.Input.Sent);
        s.Blue.On = false;
        s.Poll(4000);
        Assert.Equal(2, s.Messages.Count);                      // off: no more messages
    }

    [Fact]
    public void OffAndOnRightAfterTheClickDoesNotUseASecondItem()
    {
        var s = new Sim { ItemWorks = false, BluePresent = false };
        s.Blue.On = true;
        s.Poll(1);
        s.Blue.On = false;
        s.Poll(1);
        s.Blue.On = true;
        s.Poll(1);
        s.BluePresent = true;
        s.Poll(20);
        Assert.Equal(["blue"], s.Input.Sent);
    }

    [Fact]
    public void NothingWhileNotReadyNotInFrontOrTheUserIsBusy()
    {
        var s = new Sim { BluePresent = false, ExpPresent = false, Ready = false };
        s.Blue.On = s.Exp.On = true;
        s.Poll(30);
        s.Ready = true;
        s.Input.Foreground = false;
        s.Poll(30);
        Assert.Equal(GunSwapper.WaitForeground, s.Blue.Status);
        s.Input.Foreground = true;
        s.Input.Busy = true;
        s.Poll(30);
        Assert.Empty(s.Input.Sent);
        Assert.Empty(s.Messages);
        s.Input.Busy = false;
        s.Poll(30);
        Assert.Equal(["blue", "down", "card", "up"], s.Input.Sent);
    }

    // ---------------------------------------------------------------- บัพมอน

    [Fact]
    public void WholeCardSequence()
    {
        var s = new Sim();
        s.Exp.On = true;
        s.Poll(20);
        Assert.Empty(s.Input.Sent);
        s.ExpPresent = false;
        s.Poll(15);
        Assert.Equal(["down", "card", "up"], s.Input.Sent);
        Assert.True(s.AtTop);
        Assert.Equal(["กดบัพมอน 300 ตัวแล้ว"], s.Texts);
        Assert.False(s.Queue.Holds(s.Exp));
    }

    [Theory]
    [InlineData(true, false)]    // buff gone, panel (or tooltip text) on screen
    [InlineData(false, true)]    // no panel, buff still there
    public void BothConditionsAreNeeded(bool buffGone, bool panelGone)
    {
        var s = new Sim { ExpPresent = !buffGone, PanelGone = panelGone };
        s.Exp.On = true;
        s.Poll(100);
        Assert.Empty(s.Input.Sent);
        Assert.Empty(s.Messages);
        s.ExpPresent = false;
        s.PanelGone = true;
        s.Poll(15);
        Assert.Equal(["down", "card", "up"], s.Input.Sent);
    }

    /// <summary>The panel condition itself: true 10 s after app start without a count ever seen; tooltip text
    /// over the counter or a number starts the wait again.</summary>
    [Fact]
    public void PanelGoneNeedsTenSecondsWithoutPanelOrTooltip()
    {
        var k = new KillDetector(W, HudTestData.Glyphs, new HudReadings());
        DateTime At(int s) => T0.AddSeconds(s);
        Assert.False(k.PanelGone(T0));
        for (int i = 0; i <= 10; i++)
        {
            k.Update(i % 2 == 0 ? KillObservation.Gone : KillObservation.Unreadable, At(i));
            Assert.Equal(i == 10, k.PanelGone(At(i)));
        }
        k.Update(KillObservation.CoveredByText, At(11));
        Assert.False(k.PanelGone(At(11)));
        for (int i = 12; i < 22; i++) { k.Update(KillObservation.Gone, At(i)); Assert.False(k.PanelGone(At(i))); }
        k.Update(KillObservation.Of(12), At(22));
        Assert.False(k.PanelGone(At(22)));
        k.Update(KillObservation.Gone, At(23));
        k.Reset();
        Assert.False(k.PanelGone(At(60)));
    }

    [Fact]
    public void BuffGoneAlsoWithoutEverSeeingIt()
    {
        var d = BuffDetector.ExpCard(W, new HudReadings());
        for (int i = 0; i <= 10; i++) { d.Update(false, T0.AddSeconds(i)); Assert.Equal(i == 10, d.Gone(T0.AddSeconds(i))); }
        d.Update(true, T0.AddSeconds(11));
        Assert.True(d.Present);
        Assert.False(d.Gone(T0.AddSeconds(11)));
    }

    [Fact]
    public void ClosedInventoryIsOpenedOnce()
    {
        var s = new Sim { Open = false, ExpPresent = false };
        s.Exp.On = true;
        s.Poll(20);
        Assert.Equal(["i", "down", "card", "up"], s.Input.Sent);
        Assert.True(s.Open);
    }

    [Fact]
    public void RefusedCardIsAFailureRepeatedEvery30Minutes()
    {
        var s = new Sim { ExpPresent = false, CardWorks = false };
        s.Exp.On = true;
        s.Poll(1700);
        Assert.Equal(["down", "card", "up"], s.Input.Sent);
        Assert.Equal(["กดบัพมอน 300 ตัวไม่สำเร็จ: กดการ์ดแล้วแต่บัพไม่ขึ้น"], s.Texts);
        s.Poll(1850);
        Assert.Equal(2, s.Messages.Count);
        Assert.InRange(s.Messages[1].At - s.Messages[0].At, 1800, 1815);
        s.CardWorks = true;
        s.Poll(1800);
        Assert.Equal("กดบัพมอน 300 ตัวแล้ว", s.Texts[^1]);
        Assert.Equal(3, s.Messages.Count);
    }

    [Fact]
    public void MissingCardStillScrollsBackToTheGuns()
    {
        var s = new Sim { ExpPresent = false, CardThere = false };
        s.Exp.On = true;
        s.Poll(40);
        Assert.Equal(["down", "up"], s.Input.Sent);
        Assert.True(s.AtTop);
        Assert.Equal(["กดบัพมอน 300 ตัวไม่สำเร็จ: หาการ์ดบัพมอนในช่องเก็บของไม่เจอ"], s.Texts);
    }

    [Fact]
    public void ScrollingBackIsTriedAgainAndReportedWhenTheGunsStayAway()
    {
        var s = new Sim { ExpPresent = false, UpWorks = false };
        s.Exp.On = true;
        s.Poll(60);
        Assert.Equal(["down", "card", "up", "up", "up"], s.Input.Sent);
        Assert.Equal(["กดบัพมอน 300 ตัวแล้ว (เลื่อนช่องเก็บของกลับบนสุดไม่ได้)"], s.Texts);
        Assert.False(s.Queue.Holds(s.Exp));
    }

    [Fact]
    public void WheelThatNeverWorksEndsAsAFailure()
    {
        var s = new Sim { ExpPresent = false };
        s.Input.WheelWorks = false;
        s.Exp.On = true;
        s.Poll(60);
        Assert.StartsWith("กดบัพมอน 300 ตัวไม่สำเร็จ: เลื่อนช่องเก็บของไม่ได้", Assert.Single(s.Texts));
        Assert.False(s.Queue.Holds(s.Exp));
    }

    [Fact]
    public void SwitchedOffHalfWayOnlyScrollsBack()
    {
        var s = new Sim { ExpPresent = false };
        s.Exp.On = true;
        s.Poll(1);
        Assert.False(s.AtTop);
        s.Exp.On = false;
        s.Poll(20);
        Assert.Equal(["down", "up"], s.Input.Sent);
        Assert.Empty(s.Messages);
        Assert.False(s.Queue.Holds(s.Exp));
        Assert.Equal("ปิด", s.Exp.Status);
    }

    // ---------------------------------------------------------------- one action at a time

    [Fact]
    public void CardSequenceAndGunSwapNeverOverlap()
    {
        // The card becomes due at every offset around the gun swap's click at 21 s.
        for (int start = 12; start < 26; start++)
        {
            var s = new Sim();
            s.Swapper.On = s.Exp.On = s.Blue.On = true;
            s.Poll(start);
            s.ExpPresent = s.BluePresent = false;
            s.Poll(120 - start);
            var sent = s.Input.Sent;
            int down = sent.IndexOf("down");
            Assert.Equal(["down", "card", "up"], sent.Skip(down).Take(3));      // nothing in between
            Assert.Single(sent, x => x == "card");
            Assert.Single(sent, x => x == "blue");
            Assert.True(s.Swapper.On);                                          // the scrolled grid was no failed swap
            Assert.InRange(sent.Count(x => x == "gun"), 3, 5);
            Assert.Equal(2, s.Messages.Count);
            Assert.All(s.Log.Zip(s.Log.Skip(1)), p => Assert.True(p.Second.At > p.First.At, $"two inputs in one poll at {p.First.At}"));
        }
    }

    [Fact]
    public void TwoModesDoNotToggleTheInventoryShut()
    {
        var s = new Sim { Open = false, ExpPresent = false };
        s.Swapper.On = s.Exp.On = true;
        s.Poll(20);
        Assert.Single(s.Input.Sent, x => x == "i");
        Assert.True(s.Open);
    }

    [Fact]
    public void QueueGivesTurnsInOrder()
    {
        var q = new OwnerActionQueue();
        object a = "a", b = "b", c = "c";
        Assert.True(q.TryStart(a, T0));
        Assert.False(q.TryStart(b, T0));
        Assert.False(q.TryStart(c, T0));
        Assert.True(q.BusyFor(b));
        q.Release(a);
        Assert.False(q.TryStart(c, T0.AddSeconds(1)));     // b asked first
        Assert.True(q.TryStart(b, T0.AddSeconds(1)));
        q.Release(b);
        Assert.True(q.TryStart(c, T0.AddSeconds(2)));
        Assert.False(q.TryStart(a, T0.AddSeconds(2)));
        q.Release(c);
        Assert.True(q.TryStart(b, T0.AddSeconds(9)));      // a stopped asking
    }

    // ---------------------------------------------------------------- owner gate

    [Fact]
    public void OnlyForTheOwnerDirectlyUnderTheBuffLinesAndOffAtStart()
    {
        using (var friend = new Watcher(W)) Assert.Empty(friend.BuffModes);
        Assert.Equal(["expCard", "blueCard"], Kill(owner: false).Subs!.Select(x => x.Id));
        Assert.Equal(["expCard", "autoExpCard", "blueCard", "autoBlueCard"], Kill(owner: true).Subs!.Select(x => x.Id));
        Assert.Equal(["กดบัพมอน 300 ตัวอัตโนมัติ", "เติมใบฟ้าอัตโนมัติ"], Kill(owner: true).Subs!.Where(x => x.Mode).Select(x => x.Label));

        using var watcher = new Watcher(W, new FakeInput());
        Assert.Equal(["autoExpCard", "autoBlueCard"], watcher.BuffModes.Select(m => m.AlertId));
        Assert.All(watcher.BuffModes, m => Assert.False(m.On));
        Assert.DoesNotContain("auto", JsonSerializer.Serialize(new AppSettings().AlertsEnabled));

        static AlertRowSpec Kill(bool owner) => AlertRowCatalog.Shown(owner).Single(r => r.Id == AlertIds.Kill300);
    }

    /// <summary>Every label and status of the two lines fits its column on one line.</summary>
    [Fact]
    public void LabelsAndStatusesFitTheirColumns()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                using var row = new AlertRow(AlertRowCatalog.Shown(owner: true).Single(r => r.Id == AlertIds.Kill300)) { Width = 424, Height = 180 };
                row.PerformLayout();
                string[] longest = ["รอปล่อยเมาส์/ปุ่ม", "กำลังเติม...", "รอยานเกิดใหม่", "กำลังกดบัพ...", "ลองใหม่ 18:30", "รอหน้าจอเกม", "หยุดชั่วคราว", GunSwapper.WaitForeground];
                foreach (var label in row.Controls.OfType<System.Windows.Forms.Label>().Where(l => l.Text.EndsWith("อัตโนมัติ")))
                {
                    Assert.True(Width(label.Text, label.Font) <= label.Width, label.Text);
                    var now = row.Controls.OfType<System.Windows.Forms.Label>().Single(l => l.Top == label.Top && l.Left > label.Left);
                    foreach (string s in longest) Assert.True(Width(s, now.Font) <= now.Width, $"{s}: {Width(s, now.Font)} > {now.Width}");
                }
            }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);

        static int Width(string s, Font f) => System.Windows.Forms.TextRenderer.MeasureText(s, f).Width;
    }

    [Fact]
    public void GameGoneSwitchesOff()
    {
        var s = new Sim { ExpPresent = false };
        s.Exp.On = s.Blue.On = true;
        s.Poll(1);
        s.Exp.GameGone();
        s.Blue.GameGone();
        Assert.False(s.Exp.On);
        Assert.False(s.Blue.On);
        Assert.False(s.Queue.BusyFor(s));
    }
}
