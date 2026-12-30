using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using ScreenWatcher.Collection;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Detection.Hud;
using ScreenWatcher.Diagnostics;
using ScreenWatcher.Imaging;
using Xunit.Abstractions;
using static ScreenWatcher.Tests.HudTestData;

namespace ScreenWatcher.Tests;

/// <summary>
/// Level line (EXP stall row, EXP test): the level from the line "Lv.88 50.61%" at the bottom centre. Lossless frames show
/// levels 85 (2026-11-18) and 88 (trial PNGs); the trial's JPEG evidence shows 87 -> 88 between
/// 03:27 and 06:20 (the level-up that opened the quest panel).
/// </summary>
public class LevelTests(ITestOutputHelper output)
{
    static readonly WatcherConfig C = TestData.Config;
    static readonly LevelReader Reader = new(C.Level);
    static readonly DateTime T0 = new(2026, 11, 19, 4, 20, 0);
    static string Field(string f) => Path.Combine(TestData.SamplesDir, "field-2026-11-19", f);

    static Frame Load(string path)
    {
        using var bmp = new Bitmap(path);
        return Frame.FromBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
    }

    public static IEnumerable<object[]> Lossless() =>
    [
        [new FullSample("field-2026-11-19/inventory_full_message.png", 0, 0, 1024, 768), 88],
        [new FullSample("field-2026-11-19/full/095352_339_full_event_unreadable.png", 0, 0, 1024, 768), 88],
        [new FullSample("field-2026-11-19/full/095643_337_full_event_unreadable.png", 0, 0, 1024, 768), 88],
        [Live1, 85], [Live2, 85], [Live3, 85], [Kill298, 85], [Kill299, 85], [GunEmpty, 85],
        [Alive1920, 85], [SmallA, 85], [SmallB, 85], [SmallC, 85], [MissileEmpty, 85], [Dead1024, 85],
    ];

    [Theory]
    [MemberData(nameof(Lossless))]
    public void Lossless_frames_read_the_level(FullSample sample, int level) =>
        Assert.Equal(level, Reader.Read(sample.Load(), HudScale.One));

    [Fact]
    public void Jpeg_trial_frames_read_the_right_level_or_nothing_never_a_wrong_one()
    {
        // Level by time (read by eye on the frames): 87 until 03:27, 88 from 06:20.
        var files = Directory.GetFiles(Field("full"), "*.jpg").Concat(Directory.GetFiles(Field(""), "*full*.jpg"));
        int read = 0;
        foreach (var f in files)
        {
            string name = Path.GetFileName(f);
            int expected = name.StartsWith("false_sp") || string.CompareOrdinal(name, "04") < 0 ? 87 : 88;
            int? got = Reader.Read(Load(f), HudScale.One);
            output.WriteLine($"{name}: {got?.ToString() ?? "?"}");
            if (got is not null) { Assert.Equal(expected, got); read++; }
        }
        Assert.True(read >= 8, $"only {read} JPEG frames read");
    }

    [Fact]
    public void Owner_client_1920x1200_at_hud_scale_1_11_reads_the_level_in_Tahoma_11()
    {
        // Live capture 2026-11-19 12:58 (the owner's current window): "Lv.88 86.69%", Tahoma 11 px.
        var frame = Load(Path.Combine(TestData.SamplesDir, "live-2026-11-19", "full_1920x1200.png"));
        Assert.Equal(88, Reader.Read(frame, new HudScale(1.1125, 1.115)));
    }

    [Fact]
    public void Level_digits_at_1_0_are_Tahoma_10_and_at_1920x1200_Tahoma_11()
    {
        static string Cropped(string[] rows)
        {
            int x0 = Enumerable.Range(0, rows[0].Length).First(x => rows.Any(r => r[x] == '#'));
            int x1 = Enumerable.Range(0, rows[0].Length).Last(x => rows.Any(r => r[x] == '#'));
            return string.Join("/", rows.Select(r => r[x0..(x1 + 1)]));
        }
        foreach (var (d, rows) in C.Level.Digits)
            Assert.Equal(Cropped(rows), CountFont.Glyph("Tahoma", 10, d[0]));
        foreach (var (d, rows) in C.Items.CountGlyphs)   // the item counts' Tahoma 11 digits = the 1920x1200 level digits
            Assert.Equal(string.Join("/", rows), CountFont.Glyph("Tahoma", 11, d[0]));
    }

    [Fact]
    public void No_level_line_no_reading()
    {
        Assert.Null(Reader.Read(TestData.ClientFrame("{1BB4016B-B041-4A52-9FE4-810346C3AC59}.png", 0, 0, 1024, 768), HudScale.One));
        Assert.Null(Reader.Read(Frame.FromBitmap(new Bitmap(1024, 768), new Rectangle(0, 0, 1024, 768)), HudScale.One));
        // The line moved out of the client (cut off at the bottom): nothing read.
        using var bmp = new Bitmap(Field("inventory_full_message.png"));
        Assert.Null(Reader.Read(Frame.FromBitmap(bmp, new Rectangle(0, 0, 1024, 760)), HudScale.One));
    }

    /// <summary>SYNTHETIC: the 1024x768 sample stretched (nearest neighbour, as a bitmap font is
    /// drawn larger) to a ~1.3 client. No real ~1.3 frame shows the line whole.</summary>
    [Theory]
    [InlineData(1.25)]
    [InlineData(1.305)]
    public void Stretched_line_is_read_at_about_1_3(double up)
    {
        using var src = new Bitmap(Field("inventory_full_message.png"));
        int w = (int)Math.Round(1024 * up), h = (int)Math.Round(768 * up);
        using var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(src, new Rectangle(0, 0, w, h));
        }
        Assert.Equal(88, Reader.Read(Frame.FromBitmap(dst, new Rectangle(0, 0, w, h)), new HudScale(up, up)));
    }

    // ------------------------------------------------------------- percentage (EXP test)

    /// <summary>Percentages read by eye on zoomed crops of every lossless frame's line (2026-11-19).</summary>
    public static IEnumerable<object[]> LosslessPct() =>
    [
        [new FullSample("field-2026-11-19/inventory_full_message.png", 0, 0, 1024, 768), 88, "50.61"],
        [new FullSample("field-2026-11-19/full/095352_339_full_event_unreadable.png", 0, 0, 1024, 768), 88, "51.21"],
        [new FullSample("field-2026-11-19/full/095643_337_full_event_unreadable.png", 0, 0, 1024, 768), 88, "51.45"],
        [Live1, 85, "30.25"], [Live2, 85, "30.42"], [Live3, 85, "30.49"], [Kill298, 85, "57.68"], [Kill299, 85, "57.74"],
        [GunEmpty, 85, "56.18"], [Alive1920, 85, "38.59"], [SmallA, 85, "23.94"], [SmallB, 85, "26.37"], [SmallC, 85, "26.37"],
        [MissileEmpty, 85, "28.26"], [Dead1024, 85, "38.06"],
    ];

    [Theory]
    [MemberData(nameof(LosslessPct))]
    public void Lossless_frames_read_the_percentage(FullSample sample, int level, string pct)
    {
        var line = Reader.ReadLine(sample.Load(), HudScale.One);
        Assert.Equal(level, line?.Level);
        Assert.Equal(pct, line?.PctText);
    }

    [Fact]
    public void Owner_client_1920x1200_reads_86_69_percent()
    {
        var frame = Load(Path.Combine(TestData.SamplesDir, "live-2026-11-19", "full_1920x1200.png"));
        Assert.Equal(new LevelLine(88, 8669), Reader.ReadLine(frame, new HudScale(1.1125, 1.115)));
    }

    [Fact]
    public void Owner_client_1920x1200_reads_a_1_after_the_dot_three_columns_away()
    {
        // Live capture 2026-11-19 14:13 (read-only WGC, the EXP live check): "Lv.89 3.14%"; at 11 px the
        // "1" stands 3 blank columns after the dot. Read at the watcher's measured scale and around it.
        var frame = Load(Path.Combine(TestData.SamplesDir, "live-2026-11-19", "full_1920x1200_lv89_3.14pct.png"));
        foreach (var s in new[] { new HudScale(1.11, 1.11), new HudScale(1.1125, 1.115), new HudScale(1.10, 1.12) })
            Assert.Equal(new LevelLine(89, 314), Reader.ReadLine(frame, s));
    }

    [Fact]
    public void Scenery_touching_a_percentage_digit_gives_a_question_mark_not_a_number()
    {
        // Live capture 2026-11-19 14:18:34: "Lv.89 4.39%" with light-grey scenery pixels right above the
        // "4" (they join its ink columns). The second before and after read 4.39 %.
        var frame = Load(Path.Combine(TestData.SamplesDir, "live-2026-11-19", "full_1920x1200_lv89_scenery_touches_digit.png"));
        Assert.Equal(new LevelLine(89, null), Reader.ReadLine(frame, new HudScale(1.11, 1.11)));
    }

    [Fact]
    public void Jpeg_trial_frames_read_the_right_percentage_or_nothing_never_a_wrong_one()
    {
        // Read by eye on zoomed crops of each frame's line.
        var byEye = new Dictionary<string, string>
        {
            ["false_shield_out_full.jpg"] = "17.22", ["false_sp_out_full.jpg"] = "36.39", ["levelup_quest_popup_full.jpg"] = "48.51",
            ["unreadable_in_town_shop_full.jpg"] = "51.21", ["004703_335_kill300_full.jpg"] = "19.64", ["012821_333_kill300_full.jpg"] = "34.83",
            ["013353_581_miss_full.jpg"] = "36.52", ["021010_333_kill300_full.jpg"] = "48.04", ["024813_331_kill300_full.jpg"] = "62.66",
            ["032714_336_kill300_full.jpg"] = "76.88", ["062059_332_fuelLow_full.jpg"] = "16.38", ["083814_332_fuelLow_full.jpg"] = "38.50",
            ["095356_331_unreadable_full.jpg"] = "51.21", ["095647_327_unreadable_full.jpg"] = "51.45", ["103335_340_kill300_full.jpg"] = "58.05",
        };
        int read = 0;
        foreach (var f in Directory.GetFiles(Field(""), "*.jpg", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(f);
            var line = Reader.ReadLine(Load(f), HudScale.One);
            output.WriteLine($"{name}: {line?.ToString() ?? "-"}");
            if (line?.PctHundredths is null) continue;
            Assert.Equal(byEye[name], line.Value.PctText);
            read++;
        }
        Assert.True(read >= 6, $"only {read} JPEG percentages read");
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.305)]
    public void Stretched_synthetic_line_gives_the_level_but_no_percentage(double up)
    {
        // A nearest-neighbour stretch is not Tahoma at any size: the level comes from the 4x7 cells,
        // the percentage is "?" (never guessed).
        using var src = new Bitmap(Field("inventory_full_message.png"));
        int w = (int)Math.Round(1024 * up), h = (int)Math.Round(768 * up);
        using var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(src, new Rectangle(0, 0, w, h));
        }
        Assert.Equal(new LevelLine(88, null), Reader.ReadLine(Frame.FromBitmap(dst, new Rectangle(0, 0, w, h)), new HudScale(up, up)));
    }

    [Fact]
    public void Percentage_is_never_read_for_a_different_level()
    {
        var frame = new FullSample("field-2026-11-19/inventory_full_message.png", 0, 0, 1024, 768).Load();
        Assert.Equal(5061, Reader.ReadPercent(frame, HudScale.One, 88));
        Assert.Null(Reader.ReadPercent(frame, HudScale.One, 87));
    }

    [Fact]
    public void The_stall_alert_collects_the_level_region_which_is_not_in_the_ring()
    {
        Assert.DoesNotContain(C.Collect.Regions, r => r.Name == "level");
        var rules = new AutoCollectRules(C, C.Collect.AllRegions.Select(r => r.Name).ToArray());
        int level = rules.IndexOf("level");
        Assert.True(level >= 0);
        rules.NoteAlert(new WatchEvent(WatchEventKind.Hud, "x", T0, AlertIds.ExpStall, new Rectangle(0, 0, 1024, 768)));
        rules.Evaluate(new AutoInputs(T0, HudScale.One, true, _ => RowReading.None, _ => 0));
        Assert.True(rules.IsActive(level));
        var rc = new CollectRegion(C.Collect.AllRegions.First(r => r.Name == "level"));
        Assert.Equal(new Rectangle(382, 752, 260, 16), rc.Locate(1024, 768, HudScale.One));
    }
}
