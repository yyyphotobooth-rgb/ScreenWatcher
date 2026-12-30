using System.Drawing;
using ScreenWatcher.Detection;
using ScreenWatcher.GunSwap;

namespace ScreenWatcher.Tests;

/// <summary>Owner modes with another window in front: switch to the game, act, give the focus back.
/// Window API and input are faked: no test touches a real window.</summary>
public class ActivationTests
{
    static readonly IntPtr Game = 1, Editor = 2, Higher = 3;
    static readonly DateTime T0 = new(2026, 12, 31, 12, 0, 0);

    /// <summary>One pretend desktop: the window calls and the input share one record.</summary>
    sealed class Desktop : IGameWindow, IGunInput
    {
        public readonly List<string> Calls = [];
        public IntPtr Front = Editor, AboveGame = Higher;
        public bool Busy, Minimized;
        public long AgeMs = 60_000;
        /// <summary>SetForegroundWindow to the game works: at once, only after ALT, or never.</summary>
        public bool AllowPlain = true, AllowAfterAlt = true;
        bool _alt;

        public IntPtr Foreground() => Front;
        public bool Exists(IntPtr window) => true;
        public bool IsMinimized(IntPtr window) => Minimized;
        public void SetForeground(IntPtr window)
        {
            Calls.Add("front " + window);
            if (window != Game || AllowPlain || (_alt && AllowAfterAlt)) Front = window;
        }
        public IntPtr Above(IntPtr window) => AboveGame;
        public void PlaceBelow(IntPtr window, IntPtr above) => Calls.Add($"{window} below {above}");
        public long InputAgeMs() => AgeMs;

        public bool IsForeground(IntPtr game) => Front == game;
        public bool UserBusy() => Busy;
        public void TapAlt() { Calls.Add("alt"); _alt = true; }
        bool Send(string what) { Calls.Add(what); AgeMs = 0; return Front == Game; }
        public bool DoubleClick(IntPtr game, Point client) => Send("double");
        public bool Click(IntPtr game, Point client) => Send("click");
        public bool PressInventoryKey(IntPtr game) => Send("i");
        public bool Wheel(IntPtr game, Point client, int notches) => Send("wheel");
    }

    public static TheoryData<string> Actions => new() { "double", "click", "i", "wheel" };

    static bool Act(ActivatingInput a, string what) => what switch
    {
        "double" => a.DoubleClick(Game, default),
        "click" => a.Click(Game, default),
        "i" => a.PressInventoryKey(Game),
        _ => a.Wheel(Game, default, 1),
    };

    static ActivatingInput Activating(Desktop d, Func<DateTime>? clock = null) => new(d, d, clock ?? (() => T0), _ => { });

    [Theory]
    [MemberData(nameof(Actions))]
    public void SwitchedForTheActionThenGivenBackWithItsZOrder(string what)
    {
        var d = new Desktop();
        Assert.True(Act(Activating(d), what));
        Assert.Equal(["front 1", what, "1 below 3", "front 2"], d.Calls);
        Assert.Equal(Editor, d.Front);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void GameAlreadyInFrontIsLeftThere(string what)
    {
        var d = new Desktop { Front = Game, AgeMs = 0 };   // playing: no idle wait in the game itself
        Assert.True(Act(Activating(d), what));
        Assert.Equal([what], d.Calls);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void WaitsUntilIdleForTwoSeconds(string what)
    {
        var d = new Desktop { AgeMs = 1900 };
        var a = Activating(d);
        Assert.True(a.MustWait(Game));
        Assert.False(Act(a, what));
        Assert.Empty(d.Calls);
        d.AgeMs = 2000;
        Assert.False(a.MustWait(Game));
        Assert.True(Act(a, what));
    }

    /// <summary>Our own input resets the system's idle time: it must not make the next step wait.</summary>
    [Fact]
    public void OwnInputIsNotTheUsers()
    {
        var d = new Desktop();
        var now = T0;
        var a = Activating(d, () => now);
        Assert.True(a.DoubleClick(Game, default));
        now = now.AddSeconds(0.5);
        d.AgeMs = 500;                      // nothing since our own click
        Assert.False(a.MustWait(Game));
        now = now.AddSeconds(1);
        d.AgeMs = 200;                      // the user typed
        Assert.True(a.MustWait(Game));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void NotWhileAButtonIsHeldNorWhenMinimised(string what)
    {
        foreach (var d in new[] { new Desktop { Busy = true }, new Desktop { Minimized = true } })
        {
            Assert.False(Act(Activating(d), what));
            Assert.Empty(d.Calls);
        }
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void AltOnlyWhenWindowsRefusesAndNothingWhenStillRefused(string what)
    {
        var d = new Desktop { AllowPlain = false };
        Assert.True(Act(Activating(d), what));
        Assert.Equal(["front 1", "alt", "front 1", what, "1 below 3", "front 2"], d.Calls);

        d = new Desktop { AllowPlain = false, AllowAfterAlt = false };
        var now = T0;
        var a = Activating(d, () => now);
        var log = new List<string>();
        a.Logged += (n, _) => log.Add(n);
        Assert.False(Act(a, what));
        Assert.False(Act(a, what));         // not hammered
        Assert.Equal(["front 1", "alt", "front 1", "1 below 3", "front 2"], d.Calls);
        Assert.Equal(["activate_refused"], log);
        now = T0.AddSeconds(3);
        d.AgeMs = 60_000;
        Assert.False(Act(a, what));
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public void NoReorderingWhenNothingNormalWasAbove()
    {
        var d = new Desktop { AboveGame = IntPtr.Zero };
        Activating(d).DoubleClick(Game, default);
        Assert.Equal(["front 1", "double", "front 2"], d.Calls);
    }

    static readonly InventoryView Guns = new(true, Gun.Blue, new Point(466, 549), default);

    [Fact]
    public void GunSwapWaitsForIdleWithoutFailingThenSwitchesAndBack()
    {
        var d = new Desktop { AgeMs = 0 };
        var now = T0;
        var swapper = new GunSwapper(TestData.Config.GunSwap, Activating(d, () => now), () => now) { On = true };
        var said = new List<WatchEvent>();
        for (int t = 0; t < 120; t++)
            if (swapper.Update(Guns, now = T0.AddSeconds(t), Game, default) is { } e) said.Add(e);
        Assert.Empty(d.Calls);              // typing all along: nothing sent, nothing reported
        Assert.Empty(said);
        Assert.Equal(GunSwapper.WaitIdle, swapper.Status);
        d.AgeMs = 3000;
        swapper.Update(Guns, now = T0.AddSeconds(120), Game, default);
        Assert.Equal(["front 1", "double", "1 below 3", "front 2"], d.Calls);
    }

    [Fact]
    public void BuffModeSwitchesAndBack()
    {
        var d = new Desktop();
        var blue = new BlueCardMode(TestData.Config.AutoBuff, Activating(d), new OwnerActionQueue(), () => T0) { On = true };
        blue.Update(new(T0, Game, false, true, true), () => new CardView(true, true, new Point(10, 10), default));
        Assert.Equal(["front 1", "double", "1 below 3", "front 2"], d.Calls);
    }

    [Fact]
    public void RefusedActivationIsReportedByTheGunSwap()
    {
        var d = new Desktop { AllowPlain = false, AllowAfterAlt = false };
        var now = T0;
        var swapper = new GunSwapper(TestData.Config.GunSwap, Activating(d, () => now), () => now) { On = true };
        var said = new List<WatchEvent>();
        for (int t = 0; t < 90; t++)
            if (swapper.Update(Guns, now = T0.AddSeconds(t), Game, default) is { } e) said.Add(e);
        Assert.EndsWith("สลับไปหน้าเกมไม่ได้", Assert.Single(said).Message);
        Assert.DoesNotContain("double", d.Calls);
    }
}
