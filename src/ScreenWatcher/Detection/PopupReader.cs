using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.Detection;

/// <summary>What a ✓/✕ popup is. <c>Death</c>: its text is "ต้องการกลับเมืองหลักหรือไม่? ...". <c>Other</c>: both ends of
/// that sentence can be read and show something else (event invitation, auction question). <c>Unreadable</c>:
/// neither is certain (something drawn over the text).</summary>
public enum PopupKind { Unreadable, Death, Other }

/// <summary>A game popup with ✓/✕ buttons. <c>Close</c>: client point in the middle of the ✕.</summary>
public readonly record struct PopupView(Point Close, PopupKind Kind);

/// <summary>
/// Finds the game's centred popup band by its ✓ and ✕ glyphs on the navy body, whatever its text says
/// (the box grows with the text, so the buttons are searched along a short vertical strip). The death
/// dialog looks the same: it is told apart by both ends of its own text, independent of the HP gauge. Only on
/// the unstretched HUD: resampled text is not a safe way to recognise the death dialog. Used by the death alert
/// (everyone) and the owner-only popup closer. Read-only.
/// </summary>
public sealed class PopupReader(PopupConfig config, DialogConfig navy)
{
    sealed record Mask(int W, int H, Point[] Text, Point[] Rest);

    readonly Mask _ok = Build(config.Ok), _close = Build(config.Close);
    readonly (DeathTextEnd At, Mask Text)[] _ends = [.. config.DeathText.Select(e => (e, Build(e.Text)))];

    public PopupView? Read(Frame frame, HudScale scale)
    {
        if (Math.Abs(scale.X - 1) > config.MaxStretch || Math.Abs(scale.Y - 1) > config.MaxStretch) return null;
        int cx = frame.Width / 2, cy = frame.Height / 2;
        for (int y = cy + config.CloseY[0]; y <= cy + config.CloseY[1]; y++)
            for (int x = cx + config.CloseX - 1; x <= cx + config.CloseX + 1; x++)
            {
                if (!Matches(frame, _close, x, y, config.CloseMinShare)) continue;
                if (!Near(frame, _ok, cx + config.OkX, y, 1, config.OkMinShare)) continue;
                if (!Body(frame, cx, y + _close.H / 2)) continue;
                return new(new Point(x + _close.W / 2, y + _close.H / 2), Kind(frame, cx, y));
            }
        return null;
    }

    PopupKind Kind(Frame f, int cx, int y)
    {
        bool other = true;
        foreach (var (at, text) in _ends)
        {
            int x0 = cx + at.At[0], y0 = y + at.At[1];
            if (Near(f, text, x0, y0, 3, config.DeathTextMinShare)) return PopupKind.Death;
            // Something else is there for certain only on a clean body (ink on navy) far from a match.
            other = other && Readable(f, x0 + at.Inner[0], y0, at.Inner[1] - at.Inner[0], text.H) && !Near(f, text, x0, y0, 3, config.OtherTextMaxShare, minContrast: 0);
        }
        return other ? PopupKind.Other : PopupKind.Unreadable;
    }

    /// <summary>Nothing lies over this part of the body: almost every pixel is popup navy or bright text.</summary>
    bool Readable(Frame f, int x0, int y0, int w, int h)
    {
        if (x0 < 0 || y0 < 0 || x0 + w > f.Width || y0 + h > f.Height) return false;
        var px = f.Pixels;
        int good = 0;
        for (int y = y0; y < y0 + h; y++)
            for (int x = x0; x < x0 + w; x++)
            {
                int i = (y * f.Width + x) * 4, b = px[i], g = px[i + 1], r = px[i + 2];
                if (Math.Min(r, Math.Min(g, b)) >= config.MinBright || (r <= 40 && b >= g && b - r >= 12 && b <= 110)) good++;
            }
        return good >= config.ReadableMinShare * w * h;
    }

    /// <summary>The plain navy body beside the buttons (left and right of the cross-hair).</summary>
    bool Body(Frame f, int cx, int y)
    {
        foreach (int dx in config.BodyX)
            if (f.MeanAround(cx + dx, y, navy.PatchWidth, navy.PatchHeight) is not { } c || !DeathFrameAnalyzer.IsNavy(c, navy)) return false;
        return true;
    }

    bool Near(Frame f, Mask m, int x, int y, int slack, double share, double? minContrast = null)
    {
        for (int dy = -slack; dy <= slack; dy++)
            for (int dx = -slack; dx <= slack; dx++)
                if (Matches(f, m, x + dx, y + dy, share, minContrast)) return true;
        return false;
    }

    bool Matches(Frame f, Mask m, int x, int y, double share, double? minContrast = null)
    {
        if (x < 0 || y < 0 || x + m.W > f.Width || y + m.H > f.Height) return false;
        var px = f.Pixels;
        int stride = f.Width * 4, start = y * stride + x * 4;
        int missesLeft = (int)(m.Text.Length * (1 - share));
        long text = 0, rest = 0;
        foreach (var p in m.Text)
        {
            int v = Min(px, start + p.Y * stride + p.X * 4);
            if (v < config.MinBright && --missesLeft < 0) return false;
            text += v;
        }
        foreach (var p in m.Rest) rest += Min(px, start + p.Y * stride + p.X * 4);
        return (double)text / m.Text.Length - (double)rest / m.Rest.Length >= (minContrast ?? config.MinContrast);

        static int Min(ReadOnlySpan<byte> px, int i) => Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
    }

    static Mask Build(string[] rows)
    {
        var text = new List<Point>();
        var rest = new List<Point>();
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++) (rows[y][x] == '#' ? text : rest).Add(new Point(x, y));
        return new Mask(rows[0].Length, rows.Length, [.. text], [.. rest]);
    }
}
