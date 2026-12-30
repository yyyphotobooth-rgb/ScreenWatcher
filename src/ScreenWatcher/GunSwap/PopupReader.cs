using System.Drawing;
using ScreenWatcher.Config;
using ScreenWatcher.Detection;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.GunSwap;

/// <summary>A game popup with ✓/✕ buttons. <c>Close</c>: client point in the middle of the ✕.
/// <c>IsDeathDialog</c>: its text is the "ต้องการกลับเมืองหลักหรือไม่?" question.</summary>
public readonly record struct PopupView(Point Close, bool IsDeathDialog);

/// <summary>
/// Finds the game's centred popup band by its ✓ and ✕ glyphs on the navy body, whatever its text says
/// (the box grows with the text, so the buttons are searched along a short vertical strip). The death
/// dialog looks the same: it is told apart by its own text, independent of the HP gauge. Only on the
/// unstretched HUD: resampled text is not a safe way to recognise the death dialog. Read-only.
/// </summary>
public sealed class PopupReader(PopupConfig config, DialogConfig navy)
{
    sealed record Mask(int W, int H, Point[] Text, Point[] Rest);

    readonly Mask _ok = Build(config.Ok), _close = Build(config.Close), _death = Build(config.DeathText);

    public PopupView? Read(Frame frame, HudScale scale)
    {
        if (Math.Abs(scale.X - 1) > 0.02 || Math.Abs(scale.Y - 1) > 0.02) return null;
        int cx = frame.Width / 2, cy = frame.Height / 2;
        for (int y = cy + config.CloseY[0]; y <= cy + config.CloseY[1]; y++)
            for (int x = cx + config.CloseX - 1; x <= cx + config.CloseX + 1; x++)
            {
                if (!Matches(frame, _close, x, y, config.CloseMinShare)) continue;
                if (!Near(frame, _ok, cx + config.OkX, y, 1, config.OkMinShare)) continue;
                if (!Body(frame, cx, y + _close.H / 2)) continue;
                bool death = Near(frame, _death, cx + config.DeathTextAt[0], y + config.DeathTextAt[1], 3, config.DeathTextMinShare);
                return new(new Point(x + _close.W / 2, y + _close.H / 2), death);
            }
        return null;
    }

    /// <summary>The plain navy body beside the buttons (left and right of the cross-hair).</summary>
    bool Body(Frame f, int cx, int y)
    {
        foreach (int dx in config.BodyX)
            if (f.MeanAround(cx + dx, y, navy.PatchWidth, navy.PatchHeight) is not { } c || !DeathFrameAnalyzer.IsNavy(c, navy)) return false;
        return true;
    }

    bool Near(Frame f, Mask m, int x, int y, int slack, double share)
    {
        for (int dy = -slack; dy <= slack; dy++)
            for (int dx = -slack; dx <= slack; dx++)
                if (Matches(f, m, x + dx, y + dy, share)) return true;
        return false;
    }

    bool Matches(Frame f, Mask m, int x, int y, double share)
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
        return (double)text / m.Text.Length - (double)rest / m.Rest.Length >= config.MinContrast;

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
