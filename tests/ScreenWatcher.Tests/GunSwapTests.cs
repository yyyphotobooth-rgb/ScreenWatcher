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
        public bool DoubleClick(IntPtr game, Point client) { if (ClickWorks) Clicks.Add(client); return ClickWorks; }
        public bool PressInventoryKey(IntPtr game) { KeyPresses++; return true; }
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

    /// <summary>Drives the logic one poll per second against a pretend game.</summary>
    sealed class Sim
    {
        public readonly FakeInput Input = new();
        public readonly GunSwapper Swapper;
        public readonly List<string> Journal = [];
        public DateTime Now = T0;
        public Gun Equipped = Gun.Blue;
        public bool Visible = true, OtherThere = true, GameObeys = true;
        public WatchEvent? Stopped;
        int _seenClicks;

        public Sim()
        {
            Swapper = new GunSwapper(C, Input) { On = true };
            Swapper.Logged += (n, f) => Journal.Add(n + " " + string.Join(" ", f.Select(x => $"{x.Key}={x.Value}")));
        }

        public void Poll()
        {
            if (Input.Clicks.Count > _seenClicks)
            {
                _seenClicks = Input.Clicks.Count;
                if (GameObeys) Equipped = Equipped == Gun.Blue ? Gun.Yellow : Gun.Blue;
            }
            var view = Visible ? new InventoryView(true, Equipped, OtherThere ? new Point(466, 549) : null, new Rectangle(389, 284, 382, 508)) : default;
            Stopped = Swapper.Update(view, Now, Game, Client) ?? Stopped;
            Now = Now.AddSeconds(1);
        }

        public void Poll(int n) { for (int i = 0; i < n; i++) Poll(); }

        /// <summary>Seconds from now until the next click (-1: none within the limit).</summary>
        public int SecondsToClick(int limit = 120)
        {
            int before = Input.Clicks.Count;
            for (int i = 0; i < limit; i++) { Poll(); if (Input.Clicks.Count > before) return i; }
            return -1;
        }
    }

    [Fact]
    public void BlueAfter21YellowAfter35()
    {
        var s = new Sim();
        Assert.Equal(21, s.SecondsToClick());      // blue first seen on poll 0
        Assert.Equal(1 + 34, s.SecondsToClick());  // yellow seen 1 s after the click, then 35 s
        Assert.Equal(1 + 20, s.SecondsToClick());  // blue again: 21 s
        Assert.Contains("swap by=auto from=blue to=yellow", s.Journal[0]);
        Assert.Contains("swap by=auto from=yellow to=blue", s.Journal[1]);
        Assert.Null(s.Stopped);
    }

    [Fact]
    public void ManualSwapRestartsTheTimer()
    {
        var s = new Sim();
        s.Poll(15);
        s.Equipped = Gun.Yellow;
        Assert.Equal(35, s.SecondsToClick());
        Assert.Contains("swap by=hand from=blue to=yellow", s.Journal[0]);

        s = new Sim { Equipped = Gun.Yellow };
        s.Poll(30);
        s.Equipped = Gun.Blue;
        Assert.Equal(21, s.SecondsToClick());
    }

    [Fact]
    public void TwoFailedSwapsStopTheMode()
    {
        var s = new Sim { GameObeys = false };
        s.Poll(60);
        Assert.Equal(2, s.Input.Clicks.Count);
        Assert.False(s.Swapper.On);
        Assert.NotNull(s.Stopped);
        Assert.StartsWith("เปลี่ยนปืนอัตโนมัติหยุดทำงาน: ", s.Stopped.Message);
        Assert.True(s.Stopped.Message.Length > C.StoppedMessage.Length);
        Assert.Equal(new Rectangle(389, 284, 382, 508), s.Stopped.Crop);
        Assert.Equal(2, s.Journal.Count(j => j.StartsWith("failed")));
        Assert.Contains(s.Journal, j => j.StartsWith("stopped"));
    }

    [Fact]
    public void OneFailureThenSuccessKeepsGoing()
    {
        var s = new Sim { GameObeys = false };
        for (int round = 0; round < 3; round++)
        {
            s.GameObeys = false;
            Assert.NotEqual(-1, s.SecondsToClick());
            s.Poll(3);
            s.GameObeys = true;
            Assert.NotEqual(-1, s.SecondsToClick());
            s.Poll(2);
        }
        Assert.True(s.Swapper.On);
        Assert.Null(s.Stopped);
    }

    [Fact]
    public void GunMissingFromTheGridStopsTheMode()
    {
        var s = new Sim { OtherThere = false };
        s.Poll(21 + 15);
        Assert.True(s.Swapper.On);     // one failed swap so far
        s.Poll(30);
        Assert.False(s.Swapper.On);
        Assert.Empty(s.Input.Clicks);
        Assert.Contains("ไม่เจอ", s.Stopped!.Message);
    }

    [Fact]
    public void ShortCoverIsNotAFailure()
    {
        var s = new Sim();
        s.Poll(20);
        s.OtherThere = false;   // tooltip over the grid for a few seconds
        s.Poll(6);
        s.OtherThere = true;
        Assert.Equal(0, s.SecondsToClick());
        Assert.DoesNotContain(s.Journal, j => j.StartsWith("failed"));
    }

    [Fact]
    public void ClosedInventoryPressesIOnce()
    {
        var s = new Sim { Visible = false };
        s.Poll(6);
        Assert.Equal(1, s.Input.KeyPresses);
        s.Visible = true;          // it opened: left open, normal loop
        Assert.Equal(21, s.SecondsToClick());
        Assert.Equal(1, s.Input.KeyPresses);
    }

    [Fact]
    public void InventoryThatNeverOpensStopsAfterOneKeyPress()
    {
        var s = new Sim { Visible = false };
        s.Poll(60);
        Assert.Equal(1, s.Input.KeyPresses);
        Assert.False(s.Swapper.On);
        Assert.Equal(Client, s.Stopped!.Crop);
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
        Assert.Equal(0, s.SecondsToClick());   // long due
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
        Assert.Equal(0, s.SecondsToClick());
    }

    [Fact]
    public void GameGoneSwitchesOff()
    {
        var s = new Sim();
        s.Poll(3);
        s.Swapper.GameGone();
        Assert.False(s.Swapper.On);
    }

    [Fact]
    public void WholePathOnTheSamples()
    {
        using var yb = Shot(HoldYellow);
        using var bb = Shot(HoldBlue);
        Frame yellow = ToFrame(yb), blue = ToFrame(bb);
        var input = new FakeInput();
        var swapper = new GunSwapper(C, input) { On = true };
        var log = new List<string>();
        swapper.Logged += (n, _) => log.Add(n);
        for (int t = 0; t <= 35; t++) Assert.Null(swapper.Process(yellow, HudScale.One, T0.AddSeconds(t), Game));
        Assert.InRange(Assert.Single(input.Clicks).X, 464, 467);   // the blue gun in grid slot 2
        for (int t = 36; t <= 57; t++) Assert.Null(swapper.Process(blue, HudScale.One, T0.AddSeconds(t), Game));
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
