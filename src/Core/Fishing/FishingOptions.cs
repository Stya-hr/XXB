using XXB.Core.Abstractions;

namespace XXB.Core.Fishing;

public sealed record FishingOptions
{
    public const int MinimumBiteCaptureIntervalMilliseconds = 5;
    public const int MaximumBiteCaptureIntervalMilliseconds = 100;
    public const int DefaultBiteCaptureIntervalMilliseconds = 20;
    public const int DefaultFishSchoolMinimumCount = 3;
    public const int DefaultFishSchoolCenterDistancePixels = 150;
    /// <summary>水漂检测框边缘到鱼框的到位距离（px）。</summary>
    public const int DefaultCastArrival = 30;

    public int LeftStart { get; init; } = 20;
    public int LeftEnd { get; init; } = 40;
    public int RightStart { get; init; } = 60;
    public int RightEnd { get; init; } = 80;
    public double RangeDwell { get; init; } = 0.5;
    public double FloatTimeout { get; init; } = 0.5;
    public double BiteTimeout { get; init; } = 12;
    public int BiteCaptureIntervalMilliseconds { get; init; } = DefaultBiteCaptureIntervalMilliseconds;
    public int FishSchoolMinimumCount { get; init; } = DefaultFishSchoolMinimumCount;
    public int FishSchoolCenterDistancePixels { get; init; } = DefaultFishSchoolCenterDistancePixels;
    public double MouseScaleX { get; init; } = 3.22;
    public double MouseScaleY { get; init; } = 4.60;
    public int ForwardMilliseconds { get; init; } = 150;
    public int FloatThreshold { get; init; } = 50;
    public int AlternateFloatThreshold { get; init; } = 50;
    public int LineTurn { get; init; } = 40;
    public CastMotionOptions CastMotion { get; init; } = new();
    public FindFishOptions Find { get; init; } = new();
    public StaminaVisionOptions StaminaVision { get; init; } = new();
    public WhiteLineOptions WhiteLine { get; init; } = new();
    public PatrolMethod PatrolMethod { get; init; }
    public CoastlineOptions Coastline { get; init; } = new();
    public ReelVisionOptions ReelVision { get; init; } = new();
    public bool AutoPatrol { get; init; } = true;
    /// <summary>寻路移动时按住左 Shift 奔跑；仅在 AutoPatrol 生效且方向键真的在按时按下。</summary>
    public bool Sprint { get; init; }
    /// <summary>巡线因找不到海岸停线后，冷却期间先往回走一段，把人物带离当前位置。</summary>
    public bool BackOffOnCooldown { get; init; } = true;
    public bool AutoFind { get; init; } = true;
    public bool Cast { get; init; } = true;
    public bool Reel { get; init; } = true;
    public bool Stamina { get; init; } = true;
}

public sealed record CastMotionOptions(int DragSpeed = 1400, int Arrival = FishingOptions.DefaultCastArrival,
    int HoldMilliseconds = 300, bool ClosedLoop = true);

public sealed record FindFishOptions(int WaitSeconds = 0, int OverlapThreshold = 45, int TurnSpeed = 1400)
{
    public const int DefaultSightingWindowMilliseconds = 800;
    public const int DefaultSightingHitPercent = 70;
    /// <summary>寻路时找鱼的区域：左右拉满全屏宽，纵向保持中段条带。</summary>
    public WindowRegion PatrolRegion { get; init; } = new(0, 211, WindowRegion.ReferenceWidth, 469);
    public WindowRegion GeneralRegion { get; init; } = WindowRegion.Full;
    /// <summary>巡线停手判据的观察窗口（ms）。</summary>
    public int SightingWindowMilliseconds { get; init; } = DefaultSightingWindowMilliseconds;
    /// <summary>巡线停手所需的窗口命中率（%）。不要求连续命中。</summary>
    public int SightingHitPercent { get; init; } = DefaultSightingHitPercent;

    public WindowRegion Region(bool patrolling) => patrolling ? PatrolRegion : GeneralRegion;
}

public sealed record StaminaVisionOptions
{
    public WindowRegion Region { get; init; } = new(1528, 833, 27, 46);
}

public sealed record ReelVisionOptions(int BiteThreshold = 80, int LineSegments = 9, int LooseSegments = 3, int SegmentPixels = 10)
{
    public const int MinimumRedLineClickTimingMilliseconds = 10;
    public const int MaximumRedLineClickTimingMilliseconds = 1000;
    public const int MinimumRedLineHue = 0;
    public const int MaximumRedLineHue = 179;
    public const int DefaultRedLineHueHighStart = 150;
    public const int DefaultRedLineHueLowEnd = 8;
    // 鱼线必然是斜的：实测真线 |dy/dx| 落在 0.30–0.53，水面/沙滩横向边界 0.00–0.02，
    // 竖向边框线 dx≈0。取 0.15–1.5 既能滤掉横竖干扰，又给弧顶段留出余量。
    public const double MinimumRedLineSlope = 0.15;
    public const double MaximumRedLineSlope = 1.5;

    public int RedLineThicknessThreshold { get; init; } = 8;
    public int RedLineClickCount { get; init; } = 1;
    public int RedLineClickHoldMilliseconds { get; init; } = 50;
    public int RedLineClickIntervalMilliseconds { get; init; } = 60;
    public int RedLineHueHighStart { get; init; } = DefaultRedLineHueHighStart;
    public int RedLineHueLowEnd { get; init; } = DefaultRedLineHueLowEnd;
    public WindowRegion BiteRegion { get; init; } = WindowRegion.Full;
    public WindowRegion TensionRegion { get; init; } = new(400, 300, 1380, 350);
    public WindowRegion NewCatchDialogueRegion { get; init; } = new(1328, 780, 120, 100);
    public Dictionary<FishingImageSlot, ImageSearchOptions>? ImageSearches { get; init; }

    public ImageSearchOptions ImageSearch(FishingImageSlot slot)
    {
        var options = ImageSearches?.GetValueOrDefault(slot) ?? new();
        return slot == FishingImageSlot.Bite ? options with { Similarity = BiteThreshold } : options;
    }
}

/// <summary>停线冷却时的后退脱离：一段固定时长的 S，用来把人物从卡住的位置带开。</summary>
public static class CooldownBackOff
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(2.5);

    public static bool IsActive(bool enabled, bool safeMode, TimeSpan now, TimeSpan until) =>
        enabled && !safeMode && until != TimeSpan.Zero && now < until;
}

/// <summary>
/// 向海贴近：卡住或刚进冷却时，短促地点按 W + 巡线侧向键，让镜头朝海压低、重新看到岸线。
/// 按 <see cref="PressMilliseconds"/> 松 <see cref="GapMilliseconds"/>，总时长 <see cref="Duration"/>。
/// </summary>
public static class SeaPush
{
    public const int PressMilliseconds = 220;
    public const int GapMilliseconds = 180;
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(1.6);

    /// <summary>相对阶段起点的按键：按下拍返回 W + 侧向键，松手拍返回 None。</summary>
    public static MovementKeys Keys(MovementKeys side, TimeSpan elapsed)
    {
        var cycle = PressMilliseconds + GapMilliseconds;
        var phase = (int)(elapsed.TotalMilliseconds % cycle);
        return elapsed >= TimeSpan.Zero && phase >= 0 && phase < PressMilliseconds
            ? MovementKeys.Forward | side
            : MovementKeys.None;
    }
}
