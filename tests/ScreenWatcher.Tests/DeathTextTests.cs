using System.Drawing;
using System.Drawing.Drawing2D;
using ScreenWatcher.Detection;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.Tests;

/// <summary>The death alert's look at the dialog's text: another ✓/✕ popup over a dimmed gauge is no death, and a
/// text that cannot be checked never holds an alert back.</summary>
public class DeathTextTests
{
    const string F = "field-2026-12-30/", Death1080 = F + "115154_560_death_full.jpg", FalseAlarm = F + "163242_437_death_full.jpg";
    static readonly DateTime T0 = new(2026, 12, 27, 16, 32, 0);

    static DeathFrameAnalyzer Analyzer() => new(TestData.Config.Death, TestData.Config.Popup);
    static PopupKind? Kind(Frame f, HudScale s) => new PopupReader(TestData.Config.Popup, TestData.Config.Death.Dialog).Read(f, s)?.Kind;

    static Frame Edited(string file, Action<Graphics>? edit = null, double stretch = 1)
    {
        using var src = new Bitmap(Path.Combine(TestData.SamplesDir, file));
        using var b = new Bitmap((int)(src.Width * stretch), (int)(src.Height * stretch));
        using (var g = Graphics.FromImage(b))
        {
            g.InterpolationMode = stretch == 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height), new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
            edit?.Invoke(g);
        }
        return Frame.FromBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
    }

    /// <summary>Alerts in 60 polls of the same frame.</summary>
    static int Alerts(Frame frame, HudScale scale)
    {
        var d = new DeathDetector(TestData.Config.Death, TestData.Config.Popup);
        return Enumerable.Range(0, 60).Count(i => d.Process(frame, scale, T0.AddSeconds(i)) is not null);
    }

    /// <summary>2026-12-27 16:32: event invitation over the auction window, which dims the gauge.</summary>
    [Fact]
    public void FalseAlarmOf27DecemberIsGone()
    {
        var frame = Edited(FalseAlarm);
        var o = Analyzer().Analyze(frame, HudScale.One);
        Assert.True(o.GaugeDead && o.DialogPresent);     // the old rule: dead
        Assert.True(o.OtherPopup);
        Assert.False(o.Dead);
        Assert.Equal(0, Alerts(frame, HudScale.One));
    }

    [Theory]
    [InlineData("{27ADEBFE-44BC-48BA-913A-ADCC93EBA911}.png", 1, 37, 1024, 768)]
    [InlineData("{A8F5B88E-6719-4E06-945C-9B09AE522E1B}.png", 2, 40, 1024, 768)]
    [InlineData("from-chat/dead_1024x768_detected.png", 9, 37, 1024, 768)]
    [InlineData(Death1080, 0, 0, 1920, 1080)]                                // red scenery
    [InlineData(F + "133348_407_death_full.jpg", 0, 0, 1920, 1080)]
    [InlineData(F + "162856_444_death_full.jpg", 0, 0, 1920, 1080)]
    [InlineData(F + "164844_434_death_full.jpg", 0, 0, 1920, 1080)]
    [InlineData(F + "112705_565_death_full.jpg", 0, 0, 1920, 1080)]
    [InlineData(F + "113107_566_death_full.jpg", 0, 0, 1920, 1080)]
    [InlineData(F + "165339_448_expStall_full.jpg", 0, 0, 1920, 1080)]
    [InlineData("from-chat/warpillar_two_stacked_1905.png", 0, 0, 1024, 768)]
    public void EveryRealDeathStillAlertsOnce(string file, int x, int y, int w, int h)
    {
        var frame = TestData.DesktopClientFrame(file, x, y, w, h);
        Assert.Equal(1, Alerts(frame, HudScale.One));
        Assert.Equal(PopupKind.Death, Kind(frame, HudScale.One));
    }

    /// <summary>The only real stretched death (~1.31): text not checked, old rule.</summary>
    [Fact]
    public void RealStretchedDeathStillAlerts()
    {
        var s = HudTestData.Dead1920x1440;
        Assert.Null(Kind(s.Load(), s.Scale));
        Assert.Equal(1, Alerts(s.Load(), s.Scale));
    }

    /// <summary>SYNTHETIC: a 1.0 death stretched. Also with the scale wrongly taken for 1.0 the text is never judged "other".</summary>
    [Theory]
    [InlineData(1.0025)] [InlineData(1.005)] [InlineData(1.01)] [InlineData(1.02)] [InlineData(1.05)] [InlineData(1.11)] [InlineData(1.3)] [InlineData(1.5)]
    public void StretchedDeathStillAlerts(double k)
    {
        var frame = Edited(Death1080, stretch: k);
        Assert.Equal(1, Alerts(frame, new HudScale(k, k)));
        Assert.NotEqual(PopupKind.Other, Kind(frame, HudScale.One));
    }

    [Theory]
    [InlineData(F + "123525_815_gunSwap_full.jpg")]
    [InlineData(F + "132543_819_gunSwap_full.jpg")]
    [InlineData(F + "144042_813_gunSwap_full.jpg")]
    [InlineData(F + "221906_339_expStall_full.jpg")]
    [InlineData(F + "004216_340_unreadable_full.jpg")]    // auction question
    public void OtherPopupsAreNoDeathEvenWithADarkGauge(string file)
    {
        Assert.Equal(0, Alerts(Edited(file), HudScale.One));
        var dark = Edited(file, g => g.FillEllipse(Brushes.Black, 10, 32, 144, 144));
        Assert.True(Analyzer().Analyze(dark, HudScale.One).GaugeDead);
        Assert.Equal(PopupKind.Other, Kind(dark, HudScale.One));
        Assert.Equal(0, Alerts(dark, HudScale.One));
    }

    // Covers on the 1920x1080 death: text x 790..1131, y 520..533, buttons y 549..567.
    public static TheoryData<string, int, int, int, int, int> Covers => new()
    {
        { "black tooltip over the whole text", 0x000000, 780, 514, 360, 26 },
        { "white window over the whole text", 0xE0E0E0, 780, 514, 360, 26 },
        { "game tooltip (navy) over the left end", 0x04223E, 780, 514, 110, 26 },
        { "game tooltip (navy) over the right end", 0x04223E, 1030, 514, 110, 26 },
        { "something over the buttons", 0x808080, 925, 545, 70, 26 },
    };

    [Theory, MemberData(nameof(Covers))]
    public void CoveredTextOrButtonsFallBackToTheOldRule(string what, int rgb, int x, int y, int w, int h)
    {
        using var brush = new SolidBrush(Color.FromArgb(255, Color.FromArgb(rgb)));
        var frame = Edited(Death1080, g => g.FillRectangle(brush, x, y, w, h));
        Assert.True(Analyzer().Analyze(frame, HudScale.One).DialogPresent, what);
        Assert.NotEqual(PopupKind.Other, Kind(frame, HudScale.One));
        Assert.Equal(1, Alerts(frame, HudScale.One));
    }

    /// <summary>Really dead with an invitation on top: the alert comes as soon as the invitation is gone.</summary>
    [Fact]
    public void DeathUnderAnotherPopupIsOnlyDelayed()
    {
        var d = new DeathDetector(TestData.Config.Death, TestData.Config.Popup);
        Frame popup = Edited(FalseAlarm), death = Edited(Death1080);
        for (int i = 0; i < 10; i++) Assert.Null(d.Process(popup, HudScale.One, T0.AddSeconds(i)));
        Assert.True(d.Armed);
        Assert.Null(d.Process(death, HudScale.One, T0.AddSeconds(10)));
        Assert.Null(d.Process(death, HudScale.One, T0.AddSeconds(11)));
        Assert.NotNull(d.Process(death, HudScale.One, T0.AddSeconds(12)));
    }
}
