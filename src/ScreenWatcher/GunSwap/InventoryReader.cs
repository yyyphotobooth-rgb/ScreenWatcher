using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.GunSwap;

public enum Gun { Unknown, Blue, Yellow }

/// <summary>What one frame shows. <c>OtherAt</c>: client point to double-click for the gun that is not
/// equipped (null: not seen in the grid, or the equipped gun is unknown). <c>Grid</c>: middle of the item grid.</summary>
public readonly record struct InventoryView(bool Visible, Gun Equipped, Point? OtherAt, Rectangle Window, Point Grid = default);

/// <summary>
/// Finds the game's INVENTORY window anywhere on the frame (title text, else its SPI / WP label, else a
/// gun icon where the window last was), then reads which gun is in the equipped slot and where the
/// other gun is in the item grid. Slot icons are opaque, so both guns are compared pixel by pixel; the
/// lock badge corner is left out. Read-only. Templates are resampled once per HUD scale.
/// </summary>
public sealed class InventoryReader
{
    sealed record Mask(int W, int H, Point[] Text, Point[] Rest, Point[] ProbeText, Point[] ProbeRest);
    sealed record Icon(int W, int H, byte[] Rgb, bool[] Use, int Used);

    readonly GunSwapConfig _c;
    HudScale _scale = new(double.NaN, double.NaN);
    Mask _title = null!, _spi = null!, _wp = null!;
    Icon _blue = null!, _yellow = null!;
    Icon? _card, _blueItem;
    Point? _last;   // where the window was on the last frame that showed it

    /// <summary>Whole-frame searches done so far (~15 ms after a drag, ~140 ms when the window is closed;
    /// a read at the remembered place takes ~0.05 ms).</summary>
    public int Searches { get; private set; }

    readonly AutoBuffConfig? _buff;

    /// <param name="buff">Also build the pictures of the บัพมอน card and the ใบฟ้า item (<see cref="FindCard"/>, <see cref="FindBlueItem"/>).</param>
    public InventoryReader(GunSwapConfig config, AutoBuffConfig? buff = null)
    {
        _c = config;
        _buff = buff;
        Prepare(HudScale.One);
    }

    /// <param name="search">False: look only where the window last was, never over the whole frame.</param>
    public InventoryView Read(Frame frame, HudScale scale, bool search = true)
    {
        Prepare(scale);
        if (Locate(frame, search) is not { } origin) return new(false, Gun.Unknown, null, Rectangle.Empty);
        _last = origin;

        var gun = GunAt(frame, SlotAt(origin, _c.EquippedAt, 0, 0));
        Point? other = null;
        if (gun != Gun.Unknown)
        {
            var wanted = gun == Gun.Blue ? Gun.Yellow : Gun.Blue;
            for (int r = 0; r < _c.GridRows && other is null; r++)
                for (int k = 0; k < _c.GridColumns; k++)
                {
                    var slot = SlotAt(origin, _c.GridAt, k, r);
                    if (GunAt(frame, slot) != wanted) continue;
                    other = new Point(slot.X + _scale.SizeX(_c.ClickAt[0]), slot.Y + _scale.SizeY(_c.ClickAt[1]));
                    break;
                }
        }
        var w = _c.WindowRect;
        var window = Rectangle.Intersect(new Rectangle(0, 0, frame.Width, frame.Height),
            new Rectangle(origin.X + Sx(w[0]), origin.Y + Sy(w[1]), _scale.SizeX(w[2]), _scale.SizeY(w[3])));
        var middle = SlotAt(origin, _c.GridAt, _c.GridColumns / 2, _c.GridRows / 2);
        return new(true, gun, other, window, middle);
    }

    /// <summary>Where to double-click the บัพมอน card in the window the last <see cref="Read"/> found; null: not in view.</summary>
    public Point? FindCard(Frame frame) => Find(frame, _card, _buff?.CardMaxDistance ?? 0);

    /// <summary>The same for the first ใบฟ้า item in the grid (the one being worn is outside the grid).</summary>
    public Point? FindBlueItem(Frame frame) => Find(frame, _blueItem, _buff?.BlueItemMaxDistance ?? 0);

    Point? Find(Frame frame, Icon? item, double maxDistance)
    {
        if (_last is not { } origin || item is not { } icon) return null;
        for (int r = 0; r < _c.GridRows; r++)
            for (int k = 0; k < _c.GridColumns; k++)
            {
                var slot = SlotAt(origin, _c.GridAt, k, r);
                if (Distance(frame, icon, slot, maxDistance) <= maxDistance)
                    return new Point(slot.X + _scale.SizeX(_c.ClickAt[0]), slot.Y + _scale.SizeY(_c.ClickAt[1]));
            }
        return null;
    }

    int Sx(int v) => (int)Math.Round(v * _scale.X);
    int Sy(int v) => (int)Math.Round(v * _scale.Y);
    bool Scaled => Math.Abs(_scale.X - 1) > 0.02 || Math.Abs(_scale.Y - 1) > 0.02;

    Point SlotAt(Point origin, int[] at, int column, int row) =>
        new(origin.X + Sx(at[0] + column * _c.GridPitch), origin.Y + Sy(at[1] + row * _c.GridPitch));

    // ---------------------------------------------------------------- the window

    Point? Locate(Frame f, bool search)
    {
        // Cheap path: still where it was (any one sign is enough: a tooltip may cover the others).
        if (_last is { } p && (TextNear(f, _title, p, _c.TitleAt) || TextNear(f, _spi, p, _c.SpiAt) || TextNear(f, _wp, p, _c.WpAt))) return p;
        if (!search) return null;
        Searches++;
        if (Search(f, _title) is { } t) return new Point(t.X - Sx(_c.TitleAt[0]), t.Y - Sy(_c.TitleAt[1]));
        // The short labels alone are weak evidence elsewhere on the screen: both must be there.
        Point Origin(Point spi) => new(spi.X - Sx(_c.SpiAt[0]), spi.Y - Sy(_c.SpiAt[1]));
        if (Search(f, _spi, s => TextNear(f, _wp, Origin(s), _c.WpAt)) is { } found) return Origin(found);
        if (_last is { } q && GunAt(f, SlotAt(q, _c.EquippedAt, 0, 0)) != Gun.Unknown) return q;
        return null;
    }

    bool TextNear(Frame f, Mask m, Point origin, int[] at)
    {
        int slack = Scaled ? 1 : 0, x = origin.X + Sx(at[0]), y = origin.Y + Sy(at[1]);
        for (int dy = -slack; dy <= slack; dy++)
            for (int dx = -slack; dx <= slack; dx++)
                if (TextAt(f, m, x + dx, y + dy)) return true;
        return false;
    }

    /// <summary>First place on the frame with this text (and where <paramref name="confirm"/> agrees).
    /// A few text/background pixel pairs are looked at first: plain bright or dark areas leave there.</summary>
    Point? Search(Frame f, Mask m, Func<Point, bool>? confirm = null)
    {
        var px = f.Pixels;
        int stride = f.Width * 4, n = m.ProbeText.Length;
        Span<int> text = stackalloc int[n], rest = stackalloc int[n];
        for (int k = 0; k < n; k++)
        {
            text[k] = m.ProbeText[k].Y * stride + m.ProbeText[k].X * 4;
            rest[k] = m.ProbeRest[k].Y * stride + m.ProbeRest[k].X * 4;
        }
        int need = (int)(n * _c.TextMinContrast / 2);
        for (int y = 0; y <= f.Height - m.H; y++)
            for (int x = 0; x <= f.Width - m.W; x++)
            {
                int start = y * stride + x * 4, dark = 0, contrast = 0;
                for (int k = 0; k < n && dark < 3; k++)
                {
                    int i = start + text[k], j = start + rest[k];
                    int v = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
                    if (v < _c.TextMinBright) dark++;
                    contrast += v - Math.Min(px[j], Math.Min(px[j + 1], px[j + 2]));
                }
                if (dark >= 3 || contrast < need) continue;
                if (TextAt(f, m, x, y) && (confirm is null || confirm(new Point(x, y)))) return new Point(x, y);
            }
        return null;
    }

    /// <summary>Is the text exactly here?</summary>
    bool TextAt(Frame f, Mask m, int x, int y)
    {
        if (x < 0 || y < 0 || x + m.W > f.Width || y + m.H > f.Height) return false;
        var px = f.Pixels;
        int stride = f.Width * 4, start = y * stride + x * 4;
        int missesLeft = (int)(m.Text.Length * (1 - _c.TextMinShare));
        long text = 0, rest = 0;
        foreach (var p in m.Text)
        {
            int i = start + p.Y * stride + p.X * 4;
            int v = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
            if (v < _c.TextMinBright && --missesLeft < 0) return false;
            text += v;
        }
        foreach (var p in m.Rest)
        {
            int i = start + p.Y * stride + p.X * 4;
            rest += Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
        }
        return (double)text / m.Text.Length - (double)rest / m.Rest.Length >= _c.TextMinContrast;
    }

    // ---------------------------------------------------------------- the guns

    Gun GunAt(Frame f, Point slot)
    {
        double blue = Distance(f, _blue, slot, _c.MaxDistance), yellow = Distance(f, _yellow, slot, _c.MaxDistance);
        if (Math.Min(blue, yellow) > _c.MaxDistance) return Gun.Unknown;
        return blue < yellow ? Gun.Blue : Gun.Yellow;
    }

    /// <summary>Mean colour difference per channel at the best position (1 px slack, 2 on a stretched HUD).</summary>
    double Distance(Frame f, Icon t, Point at, double limit)
    {
        int slack = Scaled ? 2 : 1;
        long best = (long)(limit * 3 * t.Used) + 1;
        bool found = false;
        var px = f.Pixels;
        int stride = f.Width * 4;
        for (int y = at.Y - slack; y <= at.Y + slack; y++)
            for (int x = at.X - slack; x <= at.X + slack; x++)
            {
                if (x < 0 || y < 0 || x + t.W > f.Width || y + t.H > f.Height) continue;
                long sum = 0;
                for (int j = 0; j < t.H && sum < best; j++)
                    for (int i = 0; i < t.W; i++)
                    {
                        int n = j * t.W + i;
                        if (!t.Use[n]) continue;
                        int s = (y + j) * stride + (x + i) * 4;
                        sum += Math.Abs(px[s + 2] - t.Rgb[n * 3]) + Math.Abs(px[s + 1] - t.Rgb[n * 3 + 1]) + Math.Abs(px[s] - t.Rgb[n * 3 + 2]);
                    }
                if (sum < best) { best = sum; found = true; }
            }
        return found ? best / (3.0 * t.Used) : double.MaxValue;
    }

    // ---------------------------------------------------------------- templates

    void Prepare(HudScale scale)
    {
        if (scale == _scale) return;
        _scale = scale;
        _last = null;
        _title = BuildMask(_c.Title);
        _spi = BuildMask(_c.Spi);
        _wp = BuildMask(_c.Wp);
        _blue = BuildIcon(_c.Blue);
        _yellow = BuildIcon(_c.Yellow);
        if (_buff is null) return;
        _card = BuildIcon(_buff.Card, _buff.CardFromRow);
        _blueItem = BuildIcon(_buff.BlueItem);
    }

    Mask BuildMask(string[] rows)
    {
        int w = rows[0].Length, h = rows.Length, tw = _scale.SizeX(w), th = _scale.SizeY(h);
        var text = new List<Point>();
        var rest = new List<Point>();
        for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                double v = Sample(x, y, tw, th, w, h, (i, j) => rows[j][i] == '#' ? 1 : 0);
                if (v >= 0.75) text.Add(new Point(x, y));
                else if (v <= 0.1) rest.Add(new Point(x, y));
            }
        // 8 text pixels spread over the text, each with a background pixel close to it.
        var probe = Enumerable.Range(0, 8).Select(k => text[(2 * k + 1) * text.Count / 16]).ToArray();
        var beside = probe.Select(p => rest.MinBy(q => Math.Abs(q.X - p.X) + Math.Abs(q.Y - p.Y))).ToArray();
        return new Mask(tw, th, [.. text], [.. rest], probe, beside);
    }

    Icon BuildIcon(string[] rows, int fromRow = 0)
    {
        int w = rows[0].Length / 6, h = rows.Length, tw = _scale.SizeX(w), th = _scale.SizeY(h);
        var rgb = new byte[tw * th * 3];
        var use = new bool[tw * th];
        for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                for (int c = 0; c < 3; c++)
                    rgb[(y * tw + x) * 3 + c] = (byte)Math.Round(Sample(x, y, tw, th, w, h, (i, j) => Convert.ToByte(rows[j].Substring((i * 3 + c) * 2, 2), 16)));
                use[y * tw + x] = y >= Math.Ceiling(fromRow * _scale.Y) && !(x < Math.Ceiling(_c.LockFrom[0] * _scale.X) && y >= Math.Floor(_c.LockFrom[1] * _scale.Y));
            }
        return new Icon(tw, th, rgb, use, use.Count(u => u));
    }

    /// <summary>Bilinear value of a w×h picture at pixel (x, y) of its tw×th resample.</summary>
    static double Sample(int x, int y, int tw, int th, int w, int h, Func<int, int, double> at)
    {
        double sx = Math.Clamp((x + 0.5) * w / tw - 0.5, 0, w - 1), sy = Math.Clamp((y + 0.5) * h / th - 0.5, 0, h - 1);
        int xa = (int)sx, ya = (int)sy, xb = Math.Min(xa + 1, w - 1), yb = Math.Min(ya + 1, h - 1);
        double fx = sx - xa, fy = sy - ya;
        return (at(xa, ya) * (1 - fx) + at(xb, ya) * fx) * (1 - fy) + (at(xa, yb) * (1 - fx) + at(xb, yb) * fx) * fy;
    }
}
