using ScreenWatcher.Config;
using ScreenWatcher.Imaging;

namespace ScreenWatcher.Detection;

/// <summary>
/// Death = gauge dark AND dialog present AND that dialog not certainly another popup, continuously for at
/// least HoldSeconds. When the dialog's text cannot be checked, gauge and dialog alone decide.
/// Fires once per death; re-arms only when the HP fill is seen again.
/// </summary>
public sealed class DeathDetector(DeathConfig config, PopupConfig popup) : IFrameDetector
{
    readonly DeathFrameAnalyzer _analyzer = new(config, popup);
    readonly TimeSpan _hold = TimeSpan.FromSeconds(config.HoldSeconds);
    DateTime? _since;

    public bool Armed { get; private set; } = true;

    public WatchEvent? Process(Frame frame, DateTime now) => Process(frame, HudScale.One, now);

    public WatchEvent? Process(Frame frame, HudScale scale, DateTime now) => Update(_analyzer.Analyze(frame, scale), now);

    /// <summary>What this frame says, without counting it.</summary>
    public DeathObservation Look(Frame frame, HudScale scale) => _analyzer.Analyze(frame, scale);

    public WatchEvent? Update(DeathObservation o, DateTime now)
    {
        if (!Armed)
        {
            if (o.HpFilled) Armed = true;
            return null;
        }

        if (!o.Dead)
        {
            _since = null;
            return null;
        }

        _since ??= now;
        if (now - _since.Value < _hold) return null;

        Armed = false;
        _since = null;
        return new WatchEvent(WatchEventKind.Death, config.Message, now);
    }

    public void ResetTiming() => _since = null;
}
