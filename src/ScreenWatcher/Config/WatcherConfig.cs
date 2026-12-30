using System.Text.Json;

namespace ScreenWatcher.Config;

/// <summary>All tunable values. Loaded from detectors.json (the single source of truth).</summary>
public sealed record WatcherConfig(int PollIntervalMs, WindowConfig Window, DropConfig Drop, HudScaleConfig HudScale, DeathConfig Death, CollectConfig Collect, AlertsConfig Alerts, KillConfig Kill, ItemsConfig Items, DiagnosticsConfig Diagnostics, UnreadableConfig Unreadable, LevelConfig Level, ExpTestConfig ExpTest, ExpStallConfig ExpStall, BuffConfig ExpCard, WarPillarConfig WarPillar, BuffConfig BlueCard, BuffBarConfig BuffBar, GunSwapConfig GunSwap, AutoBuffConfig AutoBuff, PopupConfig Popup)
{
    public const string FileName = "detectors.json";

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        RespectRequiredConstructorParameters = true,
    };

    public static WatcherConfig Load(string path) => Parse(File.ReadAllText(path), path);

    public static WatcherConfig Parse(string json, string source = FileName) =>
        JsonSerializer.Deserialize<WatcherConfig>(json, Options)
        ?? throw new InvalidDataException($"Empty config: {source}");
}

public sealed record WindowConfig(string TitlePrefix, string[] ExcludeTitles);

public sealed record DropConfig(int MissingChecksToFire, string Message);

/// <summary>Discord alerts: how a failed send is retried.</summary>
public sealed record AlertsConfig(double[] RetryDelaysSeconds, int QueueLimit)
{
    public IReadOnlyList<TimeSpan> RetryDelays => RetryDelaysSeconds.Select(TimeSpan.FromSeconds).ToArray();
}

/// <summary>Gauge outer-ring locator. Ring geometry is in the 1.0 layout, continuous client
/// coordinates (pixel i spans [i, i+1)).</summary>
public sealed record HudScaleConfig(
    double[] RingCenter,
    double RingOuterRadius,
    double RingInnerRadius,
    double EdgeProbePx,
    int Angles,
    double MinScale,
    double MaxScale,
    double CoarseStep,
    double RefineRange,
    double RefineStep,
    double MinScore,
    double MinPeakToMean,
    int RetryEveryPolls);

public sealed record DeathConfig(string Message, double HoldSeconds, GaugeConfig Gauge, DialogConfig Dialog);

/// <summary>Patch points are patch centres in client coordinates, as [x, y].</summary>
public sealed record GaugeConfig(
    int PatchSize,
    int[][] LeftPatches,
    int[][] RightPatches,
    int RedMinR,
    double RedMaxOtherRatio,
    int DarkMaxChannel,
    int MinHpFilledPatches);

/// <summary>Patch points are patch centres as [dx, dy] offsets from the client centre.</summary>
public sealed record DialogConfig(
    int PatchWidth,
    int PatchHeight,
    int[][] PatchOffsetsFromCenter,
    int NavyMaxR,
    int NavyMinB,
    int NavyMaxB,
    int NavyMinBMinusR,
    int MinMatchingPatches);

/// <summary>"Collect data" mode: HUD crops and full frames saved on this PC for later study.</summary>
public sealed record CollectConfig(
    double MaxMegabytes,
    double MinSecondsBetweenSaves,
    double HeartbeatSeconds,
    double FullFrameMinutes,
    int QueueLimit,
    ChangeConfig Change,
    CollectRegionConfig[] Regions,
    CollectRegionConfig[]? UnbufferedRegions = null)
{
    /// <summary>Regions collected and used for alert crops: Regions (also kept in the in-memory
    /// HUD ring) then UnbufferedRegions (not in the ring, which has an 8 MB budget).</summary>
    public IEnumerable<CollectRegionConfig> AllRegions => Regions.Concat(UnbufferedRegions ?? []);
}

/// <summary>Collect change test, see Collection/HudSignature.cs. A region changed when at least
/// MinChangedPixels (at 1.0 scale; scaled by area) changed HUD colour-key class versus the last
/// saved crop, at the best alignment within +-MaxShift pixels.</summary>
public sealed record ChangeConfig(int MaxShift, double MinChangedPixels);

/// <summary>A HUD colour: R, G, B each within [Min, Max]. With OutlineMax &gt;= 0 the pixel must
/// also have a 3x3 neighbour whose R, G and B are all &lt;= OutlineMax (outlined text). With
/// FlatRadius &gt; 0 the pixels FlatRadius to the left and right must have the same colour
/// (+-FlatTolerance per channel): flat panel fills, unlike textured scenery.</summary>
public sealed record ColourKey(string Name, int[] Min, int[] Max, int OutlineMax = -1, int FlatRadius = 0, int FlatTolerance = 2);

/// <summary>Rect = [x, y, w, h] in the 1.0 layout, offset from the anchor point and multiplied by
/// the measured HUD scale. Anchors: topLeft (0,0), topRight (W,0), bottomCenter (W/2,H),
/// center (W/2,H/2). Keys = the HUD colours whose layout the change test compares.
/// MinChangedPixels overrides the global change threshold for this region.</summary>
public sealed record CollectRegionConfig(string Name, string Anchor, int[] Rect, ColourKey[] Keys, double? MinChangedPixels = null);

/// <summary>A number drawn in fixed-pitch cells. CellX = left edge of each digit cell and Y = the
/// cells' top, in the 1.0 layout relative to the anchor (topLeft / topRight / bottomCenter);
/// the cell size is the glyph size of the named font in glyphs.json. Inks = the digit colours to
/// try, in order (Detection/Hud/Ink.cs). The field is searched
/// +-SearchPx native pixels. A digit is accepted when its match is at least MinScore and leads the
/// next best digit by MinMargin; a cell with less ink than BlankInk is blank (allowed only in
/// front of the number, and only with AllowBlank).</summary>
public sealed record DigitFieldConfig(
    string Anchor, double[] CellX, double Y, string Glyphs, string[] Inks,
    int SearchPx, double MinScore, double MinMargin, bool AllowBlank = false, double BlankInk = 4);

/// <summary>Kill counter (orange number, right edge). The alert fires when the counter reads
/// Target, or when the panel disappears while the last confirmed value was at least NearTarget.
/// A value is confirmed when it equals the previous poll's reading or continues it upwards by at
/// most MaxStepPerPoll (the counter can change every second in combat); "gone" needs StablePolls
/// polls with no digits. Re-arms when a confirmed value is below RearmBelow.
/// The panel counts as absent after AbsentSeconds without a number; a field without a number that
/// holds CoverTextMin pixels of the game's light-grey tooltip text (CoverText range per channel,
/// next to an outline at most CoverOutlineMax) is "covered" instead (see KillDetector).</summary>
public sealed record KillConfig(
    string Message, string CropRegion, int StablePolls, int Target, int NearTarget, int RearmBelow, int MaxStepPerPoll, DigitFieldConfig Field,
    int AbsentSeconds = 10, int[]? CoverText = null, int CoverTextMin = 6, int CoverOutlineMax = 25);

/// <summary>Item bar (Detection/Hud/ItemBar.cs). Slot k's frame starts at
/// (W/2 + SlotLeft + SlotPitch * k, H + SlotTop) in the 1.0 layout; its interior is 28x28, one
/// pixel in. Icons are looked for +-SearchPx around that (SearchPxScaled on a stretched HUD) and
/// accepted when the mean colour difference over IconRows cells ([rowFrom, rowTo, colFrom, colTo]
/// of the 14x14 grid) is at most IconMaxDistance. Potion kits: MarkCells ([rowFrom, rowTo, colFrom,
/// colTo]) decide the type (see ItemBarReader); a kit-like slot up to KitUncertainDistance is
/// "uncertain". Count digits: pure white (>= CountWhiteMin)
/// pixels whose four neighbours are white or outline (<= CountDarkMax), right-aligned to the icon's
/// right edge, up to CountMaxDigits digits; each digit belongs to the slot whose right edge it ends
/// at (neighbouring counts may touch); CountGlyphs holds the ten 8-row digit bitmaps seen at 1.0, and
/// CountFontFace at character heights CountFontMinHeight..MaxHeight is rendered for other scales.
/// The bar counts as visible when an icon was found or FrameMinRuns runs of FrameMinRun
/// frame-blue pixels lie on one row at the slots' top edge.
/// A slot is positively EMPTY (needed before an item counts as gone) when all four edges of its
/// frame show frame blue on at least EmptyFrameMinShare of their length, and at least
/// EmptyNavyMinShare of the IconRows cells are the empty slot's dark navy: every channel at most
/// EmptyMaxChannel and blue at least EmptyMinBlueOverRed above red.</summary>
public sealed record ItemsConfig(
    int StablePolls, int GoneStablePolls, string CropRegion, string LowMessage, string GoneMessage,
    int Slots, double SlotLeft, double SlotPitch, double SlotTop, int SearchPx, int SearchPxScaled,
    double IconMaxDistance, int[][] IconRows, int[] MarkCells, double MarkMaxDistance, double MarkMinMargin, double KitUncertainDistance,
    int CountMaxDigits, int CountBoxHeight, int CountWhiteMin, int CountDarkMax, Dictionary<string, string[]> CountGlyphs,
    string CountFontFace, int CountFontMinHeight, int CountFontMaxHeight,
    int FrameMaxR, int[] FrameG, int[] FrameB, int FrameMinRun, int FrameMinRuns,
    ItemDef[] Items,
    double EmptyFrameMinShare = 0.9, int EmptyMaxChannel = 70, int EmptyMinBlueOverRed = 4, double EmptyNavyMinShare = 0.9);

/// <summary>A watched item: alert row id, Thai name and unit, default threshold, the icon
/// pictures (icons.json) that show it, for potions the kit picture whose mark it has, and
/// optionally its own icon distance limit (else ItemsConfig.IconMaxDistance) and its own alert texts
/// (else ItemsConfig.LowMessage / GoneMessage; {0} name, {1} count, {2} unit).</summary>
public sealed record ItemDef(string Id, string Name, string Unit, int DefaultThreshold, string[] Icons, string? Mark = null, double? MaxDistance = null,
    string? LowMessage = null, string? GoneMessage = null);

/// <summary>Field-trial diagnostics (Diagnostics/): event journal, alert evidence, /miss, the
/// in-memory ring of HUD crops and the "อัตโนมัติ" collection rules.</summary>
public sealed record DiagnosticsConfig(
    double JournalMaxMegabytes, double EvidenceMaxMegabytes, int EvidenceJpegQuality, int RingSeconds, int MissNoteMaxChars,
    AutoCollectConfig Auto);

/// <summary>Collection mode "อัตโนมัติ" rules (see Collection/AutoCollectRules.cs).</summary>
public sealed record AutoCollectConfig(
    double PreSeconds, double PostSeconds,
    double ScaleAtLeast, int KillAtLeast, int ItemMargin,
    double UnknownSeconds, int ItemJump, int JumpStablePolls, double UnreadableFullFrameRepeatSeconds);

/// <summary>Row "อ่านค่าไม่ได้เกิน N วินาที" (Detection/Hud/UnreadableDetector.cs): default N, how long
/// after the first row other rows may join the same message, the message ({0} = short names) and
/// the watched rows in table order as [alert row id, short name].</summary>
public sealed record UnreadableConfig(int DefaultSeconds, double CombineSeconds, string Message, string[][] Rows);

/// <summary>Level line (Detection/Hud/LevelDetector.cs). Area = bottomCenter [x, y, w, h] in the
/// 1.0 layout; Prefix = "Lv." (7 rows), Digits = 5x7 cells ('#' ink); a cell matches with at least
/// MinScore (MinScoreScaled on a stretched HUD) of its pixels and MinMargin over the next digit
/// (fallback). Primary: FontFace digits at FontMinHeight..FontMaxHeight, at most MaxDigitGap blank
/// columns between the level digits.</summary>
public sealed record LevelConfig(
    int[] Area, int InkMin, int InkMaxSpread,
    double MinScore, double MinScoreScaled, double MinMargin, int DigitStart, int DigitPitch, int MaxDigits,
    string[] Prefix, Dictionary<string, string[]> Digits, string FontFace, int FontMinHeight, int FontMaxHeight, int MaxDigitGap, int PctMaxGap = 4);

/// <summary>Row "EXP ไม่ขยับเกิน N นาที" (Detection/Hud/ExpStallDetector.cs). Message {0} = minutes.
/// A reading (level + percentage) is stable after StablePolls equal polls; the gap between two
/// readable polls counts only up to MaxPollGapSeconds.</summary>
public sealed record ExpStallConfig(string Message, int DefaultMinutes, int MinMinutes, int MaxMinutes, int StablePolls, double MaxPollGapSeconds);

/// <summary>"ทดสอบ EXP" (ExpTest/ExpTestRunner.cs): exp gained over a set time. Readings are the level
/// line's level + percentage; a reading is stable when the previous poll read the same level and a
/// percentage at most StableMaxStepHundredths lower (exp only goes up between two polls).</summary>
public sealed record ExpTestConfig(
    int DefaultMinutes, int MinMinutes, int MaxMinutes, double ReadWaitSeconds, int StableMaxStepHundredths,
    double KillVisibleMinFraction, int ListCount, int[] MapNameRect, int[] MapZoneRect,
    TextInk MapNameInk, TextInk MapZoneInk, int MapNameMaxDiffPixels, int MapZoneMaxDiffPixels, int MapMinTextPixels);

/// <summary>Text pixels of a label: colour between Min and Max (RGB), with a dark outline pixel
/// (all channels at most OutlineMax) within one pixel.</summary>
public sealed record TextInk(int[] Min, int[] Max, int OutlineMax);

/// <summary>A timed buff on the top buff bar (Detection/Hud/BuffDetector.cs): "expCard" (บัพมอน 300 ตัว)
/// and "blueCard" (ใบฟ้า). Emblem = the buff icon's top part (hex RGB rows, 1.0 layout) whose
/// top edge is at EmblemTop; it is searched at every x from SearchLeft and +-SearchY rows
/// (SearchYScaled on a stretched HUD) and found when the mean colour difference per channel is at
/// most MaxDistance. The alert fires once the buff, seen earlier, is absent for AbsentSeconds;
/// "ไม่มีบัพ" shows after NoCardAfterPolls absent polls. Picture: <see cref="BuffBarConfig"/>.</summary>
public sealed record BuffConfig(
    string Message, double AbsentSeconds, int NoCardAfterPolls, double EmblemTop, double SearchLeft, int SearchY, int SearchYScaled,
    double MaxDistance, string[] Emblem);

/// <summary>Alert picture of the buff rows: the buff bar only. From CropLeft, CropHeight tall (1.0
/// layout); the right end is the last countdown text pixel (yellow: R,G >= TextMinRG, B <= TextMaxB,
/// rows TextRows[0]..TextRows[1]) reached from CropLeft with gaps of at most MaxGap, plus Margin;
/// FallbackWidth when no text is found.</summary>
public sealed record BuffBarConfig(
    double CropLeft, int CropHeight, int[] TextRows, int TextMinRG, int TextMaxB, int MaxGap, int Margin, int FallbackWidth);

/// <summary>War pillar ("เสาวอ") panels (Detection/Hud/WarPillarDetector.cs). Positions are the 1.0
/// layout relative to the icon box's blue line top-left corner (client y FrameY at 1.0; x is
/// searched from SearchLeft to the right edge; further panels stack downward, StackPitchY apart,
/// at most StackMax per column). TimerX/TimerY: inclusive band of the HH:MM text;
/// Crop: [x, y, width, height] of the alert picture.</summary>
public sealed record WarPillarConfig(
    string Message, int DefaultMinutes, double FrameY, int SearchY, double SearchLeft, int[] FrameColor, int FrameTolerance,
    int FrameWidth, int FrameHeight, double FrameMinShare, int OutlineMinLum, int[] TimerX, int[] TimerY, int InkMin,
    string FontFace, int FontMinHeight, int FontMaxHeight, int[] Crop, int StablePolls, int ForgetAfterMinutes,
    int[] CoverText, int CoverTextMin, int CoverOutlineMax,
    string HpMessage, int[] HpLevels, int BarBorderY, int[] BarSearchX, int BarHeight, int BarLength, int BarLengthTolerance,
    int BarBorderMaxLum, int BarBorderMinBlue, int BarLightMinLum, int FillMinRed, int FillMinRedOverBlue, int FillMaxGreenOverRed,
    int HpRiseTolerance, int StackPitchY = 0, int StackMax = 0,
    int LineMinContrast = 40, int BarMinContrast = 50, int TimerMaxGap = 8, double MissingGraceSeconds = 5);


/// <summary>Owner-only gun swap (GunSwap/). See the comments in detectors.json "gunSwap".</summary>
public sealed record GunSwapConfig(
    double BlueSeconds, double YellowSeconds, double VerifySeconds, double RetrySeconds, double NotFoundSeconds,
    int MaxFailures, double PauseSeconds, double LongFailMinutes, double HiddenSeconds, int FastPollMs, double FastWindowSeconds, double TargetMaxAgeSeconds, double SearchSeconds, 
    string ProblemMessage, string LongProblemMessage, string RecoveredMessage,
    int[] EquippedAt, int[] GridAt, int GridPitch, int GridColumns, int GridRows, int[] ClickAt, int[] WindowRect,
    double MaxDistance, int[] LockFrom, int TextMinBright, double TextMinShare, double TextMinContrast,
    string[] Title, int[] TitleAt, string[] Spi, int[] SpiAt, string[] Wp, int[] WpAt, string[] Blue, string[] Yellow);

/// <summary>Owner-only ใบฟ้า / บัพมอน modes (GunSwap/). See the comments in detectors.json "autoBuff".</summary>
public sealed record AutoBuffConfig(
    double ReadySeconds, double VerifySeconds, double RepeatMinutes, double StepSeconds, int ScrollNotches, int ScrollTries,
    string BlueDoneMessage, string BlueFailedMessage, string ExpDoneMessage, string ExpFailedMessage,
    double CardMaxDistance, int CardFromRow, string[] Card, double BlueItemMaxDistance, string[] BlueItem);

/// <summary>Popups with ✓/✕ buttons (Detection/PopupReader.cs; Grace/CloseSeconds: owner-only closer). See the comments
/// in detectors.json "popup".</summary>
public sealed record PopupConfig(
    double GraceSeconds, double CloseSeconds, int CloseX, int OkX, int[] CloseY, int[] BodyX, int MinBright, double MinContrast, double CloseMinShare, double OkMinShare,
    double MaxStretch, string[] Close, string[] Ok,
    double DeathTextMinShare, double OtherTextMaxShare, double ReadableMinShare, DeathTextEnd[] DeathText);

/// <summary>One end of the death dialog's sentence: place, the columns inside every popup box, text mask.</summary>
public sealed record DeathTextEnd(int[] At, int[] Inner, string[] Text);
