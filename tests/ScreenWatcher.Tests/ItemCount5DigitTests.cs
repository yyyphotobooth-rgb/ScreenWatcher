using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Detection.Hud;
using ScreenWatcher.Imaging;
using Xunit.Abstractions;
using static ScreenWatcher.Tests.HudTestData;

namespace ScreenWatcher.Tests;

/// <summary>
/// 1.3.3: item counts with 5 digits. A 5-digit count is wider than the slot interior and reaches
/// the slot's left frame line, touching the left neighbour's count
/// (samples/from-chat/potions_5digit_10002_1920x1080.png, native /ss at HUD 1.0: 7810 | 10002 | 976;
/// 1.3.2 read both HP and shield as unreadable). Each digit belongs to the slot whose right edge it
/// ends at; touching runs are split at the slot boundary.
/// </summary>
public class ItemCount5DigitTests(ITestOutputHelper output)
{
    static readonly ItemsConfig Cfg = TestData.Config.Items;
    static readonly IconSet Icons = IconSet.Load(Path.Combine(AppContext.BaseDirectory, IconSet.FileName));
    static readonly CountFont Font = CountFont.Render(Cfg.CountFontFace, Cfg.CountFontMinHeight, Cfg.CountFontMaxHeight, Cfg.CountGlyphs);
    static readonly FullSample Sample = new("from-chat/potions_5digit_10002_1920x1080.png", 0, 0, 1920, 1080);
    static readonly Rectangle TooltipCut = new(58, 24, 150, 16);

    static string Describe(ItemBarReading r) =>
        string.Join(" ", r.Found.Select(f => $"{f.Slot}:{f.ItemId}={f.Count?.ToString() ?? "?"}")) +
        (r.UncertainKits.Count > 0 ? " uncertain:" + string.Join(",", r.UncertainKits) : "");

    ItemBarReading Read(Bitmap client)
    {
        var r = new ItemBarReading();
        new ItemBarReader(Cfg, Icons, Font).Read(Frame.FromBitmap(client, new Rectangle(0, 0, client.Width, client.Height)), HudScale.One, r);
        output.WriteLine(Describe(r));
        return r;
    }

    static Bitmap SampleClient() => new(Path.Combine(TestData.SamplesDir, Sample.File));

    /// <summary>Native x of slot k's interior right edge (1.0 layout, 1920 wide).</summary>
    static int Right(int k) => 1920 / 2 - 161 + 31 * k + 1 + 28;
    const int InteriorTop = 1080 - 46;

    /// <summary>Clears the count band of slots <paramref name="slots"/> (interior rows 0..9 plus the
    /// band over the frame lines) to black; the icon cells (rows 10.. of the interior) stay.</summary>
    static void ClearCounts(Bitmap b, params int[] slots)
    {
        using var g = Graphics.FromImage(b);
        foreach (int k in slots)
            g.FillRectangle(Brushes.Black, Right(k) - 31, InteriorTop - 3, 33, 13);
    }

    /// <summary>Draws <paramref name="text"/> with the 1.0 count glyphs (white, 1 px apart) so that
    /// its last column is <paramref name="end"/>, top row at the interior's top.</summary>
    static void DrawCount(Bitmap b, string text, int end)
    {
        int width = text.Sum(c => Cfg.CountGlyphs[c.ToString()][0].Length) + text.Length - 1;
        int x = end - width + 1;
        foreach (char c in text)
        {
            var rows = Cfg.CountGlyphs[c.ToString()];
            for (int y = 0; y < rows.Length; y++)
                for (int i = 0; i < rows[y].Length; i++)
                    if (rows[y][i] == '#') b.SetPixel(x + i, InteriorTop + y, Color.White);
            x += rows[0].Length + 1;
        }
    }

    static (string Id, int Slot, int Count)[] Potions(ItemBarReading r) =>
        r.Found.Where(f => f.Slot is >= 1 and <= 3).Select(f => (f.ItemId, f.Slot, f.Count ?? -1)).ToArray();

    [Fact]
    public void Sample_7810_10002_976_reads_every_potion()
    {
        using var b = SampleClient();
        var r = Read(b);
        Assert.Equal([(AlertIds.HpPotions, 1, 7810), (AlertIds.ShieldPotions, 2, 10002), (AlertIds.SpPotions, 3, 976)], Potions(r));
        Assert.Empty(r.UncertainKits);
    }

    [Fact]
    public void Sample_glyphs_end_two_pixels_left_of_the_slot_edge_and_10002_reaches_the_frame_line()
    {
        // Documents the geometry the split relies on (measured on the sample).
        using var b = SampleClient();
        bool White(int x, int y) { var c = b.GetPixel(x, y); return c.R >= 250 && c.G >= 250 && c.B >= 250; }
        bool Col(int x) => Enumerable.Range(InteriorTop, 8).Any(y => White(x, y));
        Assert.True(Col(Right(1) - 2) && !Col(Right(1) - 1) && !Col(Right(1)));       // 7810 ends at right-2
        Assert.True(Col(Right(2) - 2) && !Col(Right(2) - 1));                          // 10002 ends at right-2
        int first = Enumerable.Range(Right(1) - 5, 10).First(x => x > Right(1) - 2 && Col(x));
        output.WriteLine($"10002 starts at right(1)+{first - Right(1)}");
        Assert.True(first > Right(1));                                                 // never left of the boundary
    }

    [Theory]
    [InlineData("12345", "67890")]
    [InlineData("67890", "12345")]
    [InlineData("88888", "99999")]
    [InlineData("10002", "10002")]
    [InlineData("7", "99999")]
    [InlineData("99999", "4")]
    [InlineData("88888", "1")]
    [InlineData("1", "88888")]
    [InlineData("1733", "40")]
    public void Adjacent_slots_with_long_counts_each_read_their_own_digits(string left, string right)
    {
        using var b = SampleClient();
        ClearCounts(b, 1, 2, 3);
        DrawCount(b, left, Right(1) - 2);
        DrawCount(b, right, Right(2) - 2);
        DrawCount(b, "99999", Right(3) - 2);
        var r = Read(b);
        Assert.Equal([(AlertIds.HpPotions, 1, int.Parse(left)), (AlertIds.ShieldPotions, 2, int.Parse(right)), (AlertIds.SpPotions, 3, 99999)], Potions(r));
    }

    [Theory]
    [InlineData("12345", "67890")]
    [InlineData("8", "88888")]
    public void Counts_whose_white_pixels_touch_across_the_slot_boundary_are_split_there(string left, string right)
    {
        // Left count drawn 2 px further right than the game does, so its last column is the slot's
        // right edge and the 29-px right count starts in the very next column: one white run.
        using var b = SampleClient();
        ClearCounts(b, 1, 2);
        DrawCount(b, left, Right(1));
        int width = right.Sum(c => Cfg.CountGlyphs[c.ToString()][0].Length) + right.Length - 1;
        DrawCount(b, right, Right(1) + width);
        var r = Read(b);
        Assert.Equal(int.Parse(left), r.Found.Single(f => f.Slot == 1).Count);
        Assert.Equal(int.Parse(right), r.Found.Single(f => f.Slot == 2).Count);
    }

    [Fact]
    public void Tooltip_over_the_5_digit_counts_is_unreadable_never_a_number()
    {
        using var b = SampleClient();
        using (var g = Graphics.FromImage(b))
        using (var tip = new Bitmap(Path.Combine(TestData.SamplesDir, "field-2026-11-20", "tooltip_potions_1252_crop.png")))
        {
            // The tooltip body (black, light-grey text) across the count band of slots 1..3.
            var r = new Rectangle(Right(0) + 2, InteriorTop - 4, 100, 14);
            for (int y = r.Top; y < r.Bottom; y += TooltipCut.Height)
                for (int x = r.Left; x < r.Right; x += TooltipCut.Width)
                {
                    int w = Math.Min(TooltipCut.Width, r.Right - x), h = Math.Min(TooltipCut.Height, r.Bottom - y);
                    g.DrawImage(tip, new Rectangle(x, y, w, h), new Rectangle(TooltipCut.X, TooltipCut.Y, w, h), GraphicsUnit.Pixel);
                }
        }
        var read = Read(b);
        foreach (var f in read.Found.Where(f => f.Slot is >= 1 and <= 3)) Assert.Null(f.Count);
    }
}
