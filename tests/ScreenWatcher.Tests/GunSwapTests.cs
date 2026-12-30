using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.GunSwap;
using ScreenWatcher.Imaging;
using ScreenWatcher.UI;

namespace ScreenWatcher.Tests;

/// <summary>Owner-only gun swap. The input layer is always faked here: no test sends real input.</summary>
public class GunSwapTests
{
    const string HoldYellow = "from-chat/inventory_gunA_0946.png", HoldBlue = "from-chat/inventory_gunB_0947.png";
    static readonly GunSwapConfig C = TestData.Config.GunSwap;
    static readonly IntPtr Game = 1;
    static readonly Rectangle Client = new(0, 0, 1920, 1080);
    static readonly DateTime T0 = new(2026, 12, 30, 12, 0, 0);

    sealed class FakeInput : IGunInput
    {
        public bool Foreground = true, Busy, ClickWorks = true;
        public int KeyPresses;
        public readonly List<Point> Clicks = [];
        public bool IsForeground(IntPtr game) => Foreground;
        public bool UserBusy() => Busy;
        public Action? Clicked;
        public bool DoubleClick(IntPtr game, Point client) { if (ClickWorks) { Clicks.Add(client); Clicked?.Invoke(); } return ClickWorks; }
        public bool PressInventoryKey(IntPtr game) { KeyPresses++; return true; }
        public bool Click(IntPtr game, Point client) => throw new InvalidOperationException("only the popup closer single-clicks");
        public bool Wheel(IntPtr game, Point client, int notches) => throw new InvalidOperationException("gun swap never scrolls");
    }

    static Bitmap Shot(string file) => new(Path.Combine(TestData.SamplesDir, file));
    static Frame ToFrame(Bitmap b) => Frame.FromBitmap(b, new Rectangle(0, 0, b.Width, b.Height));

    /// <summary>A sample with the inventory window cut out and put (dx, dy) further.</summary>
    static Frame Dragged(string file, int dx, int dy)
    {
        using var src = Shot(file);
        using var dst = new Bitmap(src);
        var win = new Rectangle(387, 284, 386, 508);
        using (var g = Graphics.FromImage(dst))
        {
            g.FillRectangle(Brushes.DarkSlateGray, win);
            g.DrawImage(src, new Rectangle(win.X + dx, win.Y + dy, win.Width, win.Height), win, GraphicsUnit.Pixel);
        }
        return ToFrame(dst);
    }

    static Frame Edited(string file, Action<Graphics> edit)
    {
        using var b = Shot(file);
        using (var g = Graphics.FromImage(b)) edit(g);
        return ToFrame(b);
    }

    // ---------------------------------------------------------------- reading the window

    [Theory]
    [InlineData(HoldYellow, Gun.Yellow, 465, 550)]
    [InlineData(HoldBlue, Gun.Blue, 466, 549)]
    public void ReadsBothSamples(string file, Gun equipped, int x, int y)
    {
        using var b = Shot(file);
        var v = new InventoryReader(C).Read(ToFrame(b), HudScale.One);
        Assert.True(v.Visible);
        Assert.Equal(equipped, v.Equipped);
        Assert.NotNull(v.OtherAt);
        Assert.InRange(v.OtherAt.Value.X, x - 1, x + 1);
        Assert.InRange(v.OtherAt.Value.Y, y - 1, y + 1);
        Assert.True(v.Window.Contains(v.OtherAt.Value));
    }

    [Theory]
    [InlineData(HoldYellow, Gun.Yellow, 700, 200)]
    [InlineData(HoldBlue, Gun.Blue, 700, 200)]
    [InlineData(HoldYellow, Gun.Yellow, -380, -200)]
    [InlineData(HoldBlue, Gun.Blue, 1101, 37)]
    public void ReadsADraggedWindow(string file, Gun equipped, int dx, int dy)
    {
        using var b = Shot(file);
        var reader = new InventoryReader(C);
        var home = reader.Read(ToFrame(b), HudScale.One);
        var v = reader.Read(Dragged(file, dx, dy), HudScale.One);   // same reader: the remembered place is wrong now
        Assert.Equal(equipped, v.Equipped);
        Assert.Equal(new Point(home.OtherAt!.Value.X + dx, home.OtherAt.Value.Y + dy), v.OtherAt);
    }

    [Fact]
    public void SearchesTheWholeFrameOnlyAfterAMove()
    {
        using var b = Shot(HoldYellow);
        Frame home = ToFrame(b), moved = Dragged(HoldYellow, 700, 200);
        var reader = new InventoryReader(C);
        for (int i = 0; i < 10; i++) reader.Read(home, HudScale.One);
        Assert.Equal(1, reader.Searches);
        Assert.False(reader.Read(moved, HudScale.One, search: false).Visible);
        Assert.Equal(1, reader.Searches);
        for (int i = 0; i < 10; i++) Assert.Equal(Gun.Yellow, reader.Read(moved, HudScale.One).Equipped);
        Assert.Equal(2, reader.Searches);
    }

    [Fact]
    public void ClosedInventoryIsSearchedOncePerSecond()
    {
        var closed = Edited(HoldYellow, g => g.FillRectangle(Brushes.DarkSlateGray, 387, 284, 386, 510));
        var swapper = new GunSwapper(C, new FakeInput(), () => T0) { On = true };
        for (int i = 0; i < 12; i++) swapper.Process(closed, HudScale.One, T0.AddSeconds(i * 0.25), Game);
        Assert.Equal(3, swapper.Searches);
    }

    /// <summary>SYNTHETIC: the sample stretched bilinearly (no real stretched-HUD inventory frame exists yet).</summary>
    [Theory]
    [InlineData(HoldYellow, Gun.Yellow)]
    [InlineData(HoldBlue, Gun.Blue)]
    public void ReadsAStretchedHud(string file, Gun equipped)
    {
        const double s = 1.31;
        using var b = Shot(file);
        using var big = new Bitmap((int)(b.Width * s), (int)(b.Height * s));
        using (var g = Graphics.FromImage(big))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(b, 0, 0, big.Width, big.Height);
        }
        var v = new InventoryReader(C).Read(ToFrame(big), new HudScale(s, s));
        Assert.Equal(equipped, v.Equipped);
        Assert.InRange(v.OtherAt!.Value.X, 465 * s - 4, 467 * s + 4);
        Assert.InRange(v.OtherAt.Value.Y, 549 * s - 4, 551 * s + 4);
    }

    [Fact]
    public void CoveredTitleIsStillTheInventory()
    {
        var v = new InventoryReader(C).Read(Edited(HoldYellow, g => g.FillRectangle(Brushes.Black, 385, 280, 200, 30)), HudScale.One);
        Assert.True(v.Visible);
        Assert.Equal(Gun.Yellow, v.Equipped);
    }

    [Fact]
    public void CoveredSlotsAreUnknownNotTheOtherGun()
    {
        var reader = new InventoryReader(C);
        var v = reader.Read(Edited(HoldYellow, g => g.FillRectangle(Brushes.Black, 405, 355, 35, 40)), HudScale.One);
        Assert.True(v.Visible);
        Assert.Equal(Gun.Unknown, v.Equipped);
        Assert.Null(v.OtherAt);
        v = reader.Read(Edited(HoldYellow, g => g.FillRectangle(Brushes.Black, 445, 538, 35, 35)), HudScale.One);
        Assert.Equal(Gun.Yellow, v.Equipped);
        Assert.Null(v.OtherAt);
    }

    [Fact]
    public void ClosedInventoryIsNotVisible()
    {
        var closed = Edited(HoldYellow, g => g.FillRectangle(Brushes.DarkSlateGray, 387, 284, 386, 510));
        Assert.False(new InventoryReader(C).Read(closed, HudScale.One).Visible);
        foreach (var s in new[] { HudTestData.Alive1920, HudTestData.SmallB, HudTestData.Dead1024, HudTestData.MissileEmpty })
            Assert.False(new InventoryReader(C).Read(s.Load(), HudScale.One).Visible, s.ToString());
    }

    // ---------------------------------------------------------------- the loop

    /// <summary>Drives the logic against a pretend game the way Watcher does: a poll every second plus the
    /// extra polls the swapper asks for. Everything runs on a fake clock.</summary>
    sealed class Sim
    {
        public readonly FakeInput Input = new();
        public readonly GunSwapper Swapper;
        public readonly List<string> Journal = [];
        public readonly List<DateTime> ClickTimes = [], Polls = [];
        public DateTime Now = T0;
        public Gun Equipped = Gun.Blue;
        public bool Visible = true, OtherThere = true, GameObeys = true;
        public Point Other = new(466, 549);
        /// <summary>Seconds from the click until a frame shows the other gun; from a poll's start to its frame's result.</summary>
        public double SwapLag = 0.4, PollCost = 0.02;
        public readonly List<(double At, WatchEvent Event)> Said = [];
        public WatchEvent? Stopped => Said.Count > 0 ? Said[^1].Event : null;
        public string[] Texts => [.. Said.Select(x => x.Event.Message)];

        DateTime _nextMain = T0;
        DateTime? _swapAt;

        public Sim()
        {
            Swapper = new GunSwapper(C, Input, () => Now) { On = true };
            Swapper.Logged += (n, f) => Journal.Add(n + " " + string.Join(" ", f.Select(x => $"{x.Key}={x.Value}")));
            Input.Clicked = () =>
            {
                ClickTimes.Add(Now);
                if (GameObeys) _swapAt = Now.AddSeconds(SwapLag);
                Now = Now.AddSeconds(0.34);   // the click sequence blocks the polling thread this long
            };
        }

        void OnePoll()
        {
            if (Swapper.ClickIfDue(Game)) return;
            if (_swapAt is { } at && Now >= at) { _swapAt = null; Equipped = Equipped == Gun.Blue ? Gun.Yellow : Gun.Blue; }
            Polls.Add(Now);
            var view = Visible ? new InventoryView(true, Equipped, OtherThere ? Other : null, new Rectangle(389, 284, 382, 508)) : default;
            var started = Now;
            Now = Now.AddSeconds(PollCost);
            if (Swapper.Update(view, started, Game, Client) is { } e) Said.Add(((started - T0).TotalSeconds, e));
        }

        /// <summary>One normal poll and the extra ones until the next is due.</summary>
        public void Poll()
        {
            if (Now < _nextMain) Now = _nextMain;
            _nextMain = _nextMain.AddSeconds(1);
            OnePoll();
            while (Swapper.ExtraPollDelay(Now) is { } delay && Now + delay < _nextMain) { Now += delay; OnePoll(); }
        }

        public void Poll(int n) { for (int i = 0; i < n; i++) Poll(); }

        /// <summary>Seconds from the next normal poll to the next click (-1: none within the limit).</summary>
        public double SecondsToClick(int limit = 120)
        {
            int before = ClickTimes.Count;
            var from = _nextMain;
            for (int i = 0; i < limit; i++) { Poll(); if (ClickTimes.Count > before) return (ClickTimes[before] - from).TotalSeconds; }
            return -1;
        }

        public double[] Intervals => [.. ClickTimes.Zip(ClickTimes.Skip(1), (a, b) => (b - a).TotalSeconds)];
        public int PollsBetween(DateTime from, double a, double b) => Polls.Count(p => p >= from.AddSeconds(a) && p < from.AddSeconds(b));
    }

    static void Near(double expected, double actual) => Assert.InRange(actual, expected - 0.3, expected + 0.3);

    /// <summary>Click to click, whatever the time the game needs to show the new gun.</summary>
    [Theory]
    [InlineData(0.1, 0.02)]
    [InlineData(0.4, 0.02)]
    [InlineData(1.0, 0.15)]
    [InlineData(1.9, 0.1)]
    public void ClicksLandAt21And50AfterThePreviousClick(double swapLag, double pollCost)
    {
        var s = new Sim { SwapLag = swapLag, PollCost = pollCost };
        s.Poll(450);
        Near(21, (s.ClickTimes[0] - T0).TotalSeconds);
        Assert.True(s.Intervals.Length >= 8);
        for (int i = 0; i < s.Intervals.Length; i++) Near(i % 2 == 0 ? 50 : 21, s.Intervals[i]);
        Near((s.Intervals.Length + 1) / 2 * 50 + s.Intervals.Length / 2 * 21, s.Intervals.Sum());   // no drift
        Assert.Null(s.Stopped);
        Assert.StartsWith("swap by=auto from=blue to=yellow set_s=21 actual_s=21", s.Journal[0]);
        Assert.StartsWith("swap by=auto from=yellow to=blue set_s=50 actual_s=50", s.Journal[1]);
        Assert.All(s.Journal, j => Assert.Contains("verify=ok verify_s=", j));
    }

    [Fact]
    public void PollsFasterOnlyAroundTheSwap()
    {
        var s = new Sim();
        s.Poll(120);
        var click = s.ClickTimes[0];                              // the next one is due 50 s later
        Assert.InRange(s.PollsBetween(T0, 1, 17), 15, 17);        // 1/s
        Assert.InRange(s.PollsBetween(click, -2, 0), 7, 10);      // 4/s before it is due
        Assert.InRange(s.PollsBetween(click, 0, 1.2), 1, 5);      // while verifying
        Assert.InRange(s.PollsBetween(click, 2, 46), 43, 45);     // 1/s again
        Assert.InRange(s.PollsBetween(click, 48, 50), 7, 10);
    }

    [Fact]
    public void NoExtraPollsWhenOffOrNotInFront()
    {
        var s = new Sim();
        s.Poll(20);
        Assert.NotNull(s.Swapper.ExtraPollDelay(s.Now));
        s.Input.Foreground = false;
        s.Poll();
        Assert.Null(s.Swapper.ExtraPollDelay(s.Now));
        s.Input.Foreground = true;
        s.Poll();
        s.Swapper.On = false;
        Assert.Null(s.Swapper.ExtraPollDelay(s.Now));
        Assert.False(s.Swapper.ClickIfDue(Game));
    }

    [Fact]
    public void RefusedSwapIsRetriedAfterOneSecond()
    {
        var s = new Sim { GameObeys = false };
        Assert.NotEqual(-1, s.SecondsToClick());
        s.GameObeys = true;
        s.Poll(60);
        Near(C.VerifySeconds + 1, s.Intervals[0]);                // judged after verifySeconds, then 1 s
        Assert.StartsWith("failed ", s.Journal[0]);
        Assert.Contains("set_s=21 actual_s=21", s.Journal[0]);
        Assert.Contains("verify=unchanged in_a_row=1", s.Journal[0]);
        Near(50, s.Intervals[1]);                                 // from the click that worked
        Assert.True(s.Swapper.On);
    }

    /// <summary>The slot changes only after the click was judged failed: still that click's swap.</summary>
    [Fact]
    public void LateSwapCountsFromItsClick()
    {
        var s = new Sim { SwapLag = 2.5 };
        s.Poll(85);
        Near(50, s.Intervals[0]);
        Assert.Contains(s.Journal, j => j.StartsWith("swap by=auto from=blue to=yellow"));
        Assert.DoesNotContain(s.Journal, j => j.Contains("by=hand"));
        Assert.True(s.Swapper.On);
    }

    [Fact]
    public void ClickUsesTheGunsLatestPlace()
    {
        var s = new Sim();
        s.Poll(20);
        s.Other = new Point(900, 300);
        s.SecondsToClick();
        Assert.Equal(new Point(900, 300), Assert.Single(s.Input.Clicks));
    }

    [Fact]
    public void ManualSwapRestartsTheTimer()
    {
        var s = new Sim();
        s.Poll(15);
        s.Equipped = Gun.Yellow;
        Near(50, s.SecondsToClick());
        Assert.Contains("swap by=hand from=blue to=yellow set_s=21 actual_s=15", s.Journal[0]);
        Assert.Single(s.Input.Clicks);

        s = new Sim { Equipped = Gun.Yellow };
        s.Poll(30);
        s.Equipped = Gun.Blue;
        Near(21, s.SecondsToClick());
    }

    [Fact]
    public void TwoFailedSwapsAreReportedAndTriedAgainAfter30Seconds()
    {
        var s = new Sim { GameObeys = false };
        s.Poll(50);
        Assert.Equal(2, s.Input.Clicks.Count);
        Assert.True(s.Swapper.On);
        Assert.Equal("เปลี่ยนปืนอัตโนมัติมีปัญหา: กดเปลี่ยนแล้วแต่ช่องปืนไม่เปลี่ยน", Assert.Single(s.Texts));
        Assert.Equal(new Rectangle(389, 284, 382, 508), s.Stopped!.Crop);
        Assert.StartsWith("ลองใหม่ใน ", s.Swapper.Status);
        s.Poll(10);
        Assert.InRange(s.Intervals[1], 30, 33);                   // nothing is sent during the pause
        Assert.Single(s.Texts);
        Assert.DoesNotContain(s.Journal, j => j.StartsWith("stopped"));
    }

    /// <summary>15 minutes of failures, then it works again: exactly three messages, whatever the reason.</summary>
    [Theory]
    [InlineData("gun", "หาปืนอีกกระบอกไม่เจอ")]
    [InlineData("inventory", "เปิดหน้าช่องเก็บของไม่ได้")]
    [InlineData("refused", "กดเปลี่ยนแล้วแต่ช่องปืนไม่เปลี่ยน")]
    public void FailingFor15MinutesThenWorking(string what, string reason)
    {
        var s = new Sim { OtherThere = what != "gun", Visible = what != "inventory", GameObeys = what != "refused" };
        s.Poll(15 * 60);
        Assert.True(s.Swapper.On);
        Assert.Equal(["เปลี่ยนปืนอัตโนมัติมีปัญหา: " + reason, "เปลี่ยนปืนอัตโนมัติยังมีปัญหาเกิน 10 นาทีแล้ว: " + reason], s.Texts);
        Assert.InRange(s.Said[1].At - s.Said[0].At, 600, 660);
        s.OtherThere = s.Visible = s.GameObeys = true;
        s.Poll(300);
        Assert.Equal(3, s.Said.Count);
        Assert.Equal("เปลี่ยนปืนอัตโนมัติกลับมาทำงานแล้ว", s.Texts[2]);
        Assert.InRange(s.Input.Clicks.Count, what == "refused" ? 40 : 8, 80);

        s.GameObeys = false;                                      // a new problem is reported again
        s.Poll(120);
        Assert.Equal(4, s.Said.Count);
        Assert.StartsWith("เปลี่ยนปืนอัตโนมัติมีปัญหา: ", s.Texts[3]);
    }

    /// <summary>Alt-tabbed for long: no failure time adds up, nothing is said.</summary>
    [Fact]
    public void TimeNotInFrontIsNotFailing()
    {
        var s = new Sim { OtherThere = false };
        s.Poll(60);
        Assert.Single(s.Said);
        s.Input.Foreground = false;
        s.Poll(1200);
        s.Input.Foreground = true;
        s.Poll(120);
        Assert.Single(s.Said);
    }

    [Fact]
    public void OneFailureThenSuccessKeepsGoing()
    {
        var s = new Sim { GameObeys = false };
        for (int round = 0; round < 3; round++)
        {
            s.GameObeys = false;
            Assert.NotEqual(-1, s.SecondsToClick());
            s.GameObeys = true;
            Assert.NotEqual(-1, s.SecondsToClick());
            s.Poll(2);
        }
        Assert.True(s.Swapper.On);
        Assert.Null(s.Stopped);
    }

    [Fact]
    public void ShortCoverIsNotAFailure()
    {
        var s = new Sim();
        s.Poll(20);
        s.OtherThere = false;   // tooltip over the grid for a few seconds
        s.Poll(6);
        s.OtherThere = true;
        Near(0, s.SecondsToClick());
        Assert.DoesNotContain(s.Journal, j => j.StartsWith("failed"));
    }

    [Fact]
    public void ClosedInventoryPressesIOnce()
    {
        var s = new Sim { Visible = false };
        s.Poll(6);
        Assert.Equal(1, s.Input.KeyPresses);
        s.Visible = true;          // it opened: left open, normal loop
        Near(21, s.SecondsToClick());
        Assert.Equal(1, s.Input.KeyPresses);
    }

    [Fact]
    public void InventoryThatNeverOpensGetsOneKeyPressPerTry()
    {
        var s = new Sim { Visible = false };
        s.Poll(50);
        Assert.Equal(2, s.Input.KeyPresses);                      // two tries, then the pause
        Assert.True(s.Swapper.On);
        Assert.Equal(Client, s.Stopped!.Crop);
        s.Poll(30);
        Assert.InRange(s.Input.KeyPresses, 3, 4);
    }

    [Fact]
    public void NothingIsSentWhileTheGameIsNotInFront()
    {
        var s = new Sim();
        s.Input.Foreground = false;
        s.Poll(100);
        s.Visible = false;
        s.Poll(100);
        Assert.Empty(s.Input.Clicks);
        Assert.Equal(0, s.Input.KeyPresses);
        Assert.True(s.Swapper.On);
        Assert.Equal(GunSwapper.WaitForeground, s.Swapper.Status);
        s.Visible = s.Input.Foreground = true;
        Near(0, s.SecondsToClick());   // long due
    }

    [Fact]
    public void WaitsWhileTheUserHoldsAButton()
    {
        var s = new Sim();
        s.Input.Busy = true;
        s.Poll(40);
        Assert.Empty(s.Input.Clicks);
        Assert.True(s.Swapper.On);
        s.Input.Busy = false;
        Near(0, s.SecondsToClick());
    }

    [Fact]
    public void GameGoneStaysOnButSendsNothingUntilTheGameIsReady()
    {
        var s = new Sim();
        s.Poll(3);
        s.Swapper.GameGone();
        s.Swapper.GameGone();
        Assert.True(s.Swapper.On);
        Assert.False(s.Swapper.ClickIfDue(Game));
        Assert.Equal(1, s.Journal.Count(j => j.StartsWith("waiting")));
        using var b = Shot(HoldYellow);
        var frame = ToFrame(b);
        for (int t = 0; t < 100; t++) Assert.Null(s.Swapper.Process(frame, HudScale.One, s.Now.AddSeconds(t), Game));
        Assert.Empty(s.Input.Clicks);
        Assert.Equal(GunSwapper.WaitGame, s.Swapper.Status);
        s.Swapper.GameReady();
        Near(21, s.SecondsToClick());
    }

    [Fact]
    public void WholePathOnTheSamples()
    {
        using var yb = Shot(HoldYellow);
        using var bb = Shot(HoldBlue);
        Frame yellow = ToFrame(yb), blue = ToFrame(bb);
        var input = new FakeInput();
        var now = T0;
        var swapper = new GunSwapper(C, input, () => now) { On = true };
        var log = new List<string>();
        swapper.Logged += (n, _) => log.Add(n);
        for (int t = 0; t <= 50; t++) Assert.Null(swapper.Process(yellow, HudScale.One, now = T0.AddSeconds(t), Game));
        Assert.InRange(Assert.Single(input.Clicks).X, 464, 467);   // the blue gun in grid slot 2
        for (int t = 51; t <= 72; t++) Assert.Null(swapper.Process(blue, HudScale.One, now = T0.AddSeconds(t), Game));
        Assert.Equal(2, input.Clicks.Count);
        Assert.Equal(["swap"], log);
    }

    // ---------------------------------------------------------------- owner gate, always off

    [Fact]
    public void WithoutTheFlagTheFeatureDoesNotExist()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sw-owner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(OwnerFeatures.Enabled(dir));
            File.WriteAllText(Path.Combine(dir, OwnerFeatures.FlagName), "");
            Assert.True(OwnerFeatures.Enabled(dir));
        }
        finally { Directory.Delete(dir, true); }

        using var watcher = new Watcher(TestData.Config);
        Assert.Null(watcher.GunSwap);
        Assert.DoesNotContain(AlertRowCatalog.Shown(owner: false), r => r.Id == AlertIds.GunSwap);
        Assert.Equal(AlertIds.GunSwap, AlertRowCatalog.Shown(owner: true)[^1].Id);
    }

    [Fact]
    public void AlwaysOffAtStart()
    {
        var input = new FakeInput();
        using var watcher = new Watcher(TestData.Config, input);
        Assert.False(watcher.GunSwap!.On);
        using var b = Shot(HoldYellow);
        var frame = ToFrame(b);
        for (int t = 0; t < 100; t += 10) Assert.Null(watcher.GunSwap.Process(frame, HudScale.One, T0.AddSeconds(t), Game));
        Assert.Empty(input.Clicks);
        Assert.Equal(0, input.KeyPresses);
        // Nothing in the settings file can hold the switch.
        Assert.DoesNotContain("gunSwap", JsonSerializer.Serialize(new AppSettings()), StringComparison.OrdinalIgnoreCase);
    }
}
