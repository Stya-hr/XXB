namespace XXB.Core.Fishing;

public enum PatrolMethod { WhiteLine, Coastline }
public enum CoastlineDirection { Left = 0, Right = 1, Auto = 2 }

public sealed record CoastlineOptions(string Model = "", int Confidence = 35, int MaskThreshold = 50,
    int TargetX = 50, int ShoreGap = 120, double DockBack = 1.5, double DockRight = 3, double DockForward = 3,
    double DockCooldown = 3, int DockConfirm = 3, int TurnSpeed = 1000, int MinimumTurnSpeed = 1500,
    bool AllowSeaOnlyNavigation = false, int StuckConfirm = 3, double RecoverBack = 1.2, double RecoverForward = 3,
    int RecoverAttempts = 3)
{
    public CoastlineDirection Direction { get; init; } = CoastlineDirection.Right;
}

public readonly record struct CoastlineObservation(double? Heading, double? Gap, bool DockInLane,
    bool Footing, bool RightClear, bool BackClear, bool ForwardClear,
    bool BackRightClear = false, bool ForwardRightClear = false, CoastlineMotionState Motion = CoastlineMotionState.Unknown)
{
    public bool SeaOnlyFallback { get; init; }
    public (double Slope, double X, double Y)? SeaEdge { get; init; }
    public bool LeftDockInLane { get; init; }
    public bool LeftClear { get; init; }
    public bool BackLeftClear { get; init; }
    public bool ForwardLeftClear { get; init; }
    public bool AutoReverseSignal { get; init; }

    public static CoastlineObservation FromMasks(byte[] mask, int width, int height, int feetX, int feetY,
        bool allowSeaOnlyNavigation = false)
    {
        const int sea = 1, beach = 2, dock = 4;
        var points = new List<(double X, double Y)>();
        var yMin = Math.Max(0, feetY - height / 2);
        var yMax = Math.Min(height, feetY + height / 10);
        for (var x = Math.Max(0, feetX - width * 30 / 100); x < Math.Min(width, feetX + width * 36 / 100); x += Math.Max(2, width / 100))
        {
            for (var y = yMax - 1; y >= yMin; y--)
            {
                if (mask[y * width + x] != sea)
                    continue;
                for (var below = y + 1; below < Math.Min(yMax, y + height * 14 / 100); below++)
                    if (mask[below * width + x] == beach)
                    {
                        points.Add((x, (y + below) / 2d));
                        break;
                    }
                break;
            }
        }
        double? heading = null, gap = null;
        (double Slope, double X, double Y)? shoreFit = null;
        var seaOnlyFallback = false;
        if (Fit(points, width * .12) is { } fit)
        {
            var local = Fit(points.Where(point => point.X >= feetX - width * .14 && point.X <= feetX + width * .12).ToList(),
                width * .08) ?? fit;
            var y = local.Y + local.Slope * (feetX - local.X);
            if (y >= yMin && y < yMax)
            {
                shoreFit = local;
                gap = (feetY - y) * 1080 / height;
                heading = (feetX + local.Slope * height * .4) / width;
            }
        }
        if (heading is null && allowSeaOnlyNavigation)
        {
            points.Clear();
            for (var x = Math.Max(0, feetX - width * 30 / 100); x < Math.Min(width, feetX + width * 36 / 100); x += Math.Max(2, width / 100))
            {
                var edgeY = -1;
                for (var y = yMax - 1; y >= yMin; y--)
                {
                    var value = mask[y * width + x];
                    if ((value & dock) != 0)
                        break;
                    if ((value & sea) != 0)
                    {
                        edgeY = y;
                        break;
                    }
                }
                if (edgeY >= yMin && edgeY + 1 < yMax &&
                    (mask[(edgeY + 1) * width + x] & (sea | dock)) == 0)
                    points.Add((x, edgeY + .5));
            }

            if (FitSeaEdge(points, width * .12, height * .04) is { } edgeFit)
            {
                var local = FitSeaEdge(points.Where(point => point.X >= feetX - width * .14 &&
                    point.X <= feetX + width * .12).ToList(), width * .08, height * .04) ?? edgeFit;
                var y = local.Y + local.Slope * (feetX - local.X);
                if (y >= yMin && y < yMax)
                {
                    shoreFit = local;
                    seaOnlyFallback = true;
                    gap = (feetY - y) * 1080 / height;
                    heading = (feetX + local.Slope * height * .4) / width;
                }
            }
        }
        if (heading is null && !allowSeaOnlyNavigation)
        {
            long xSum = 0;
            var count = 0;
            for (var y = yMin; y < feetY - height * .08; y++)
            for (var x = width / 20; x < width * 19 / 20; x++)
                if ((mask[y * width + x] & (sea | dock)) == sea)
                {
                    xSum += x;
                    count++;
                }
            if (count >= width * height * .02)
                heading = (double)xSum / count / width;
        }

        var footLeft = feetX - width * .035;
        var footRight = feetX + width * .035;
        var footBottom = feetY + height * .04;
        var footing = (seaOnlyFallback
            ? LandCoverage(footLeft, feetY, feetX - width * .015, footBottom) >= .9 ||
                LandCoverage(feetX + width * .015, feetY, footRight, footBottom) >= .9
            : Coverage(footLeft, feetY, feetX - width * .015, footBottom, beach) >= .55 ||
                Coverage(feetX + width * .015, feetY, footRight, footBottom, beach) >= .55) &&
            Coverage(footLeft, feetY, footRight, footBottom, dock) < .01;
        var dockInLane = HasDockInLane(1);
        return new(heading, gap, dockInLane, footing,
            Traverse(0, 1),
            Walkable(footLeft, feetY + height * .025, footRight, feetY + height * .09),
            Walkable(footLeft, feetY - height * .12, footRight, feetY - height * .04),
            Traverse(height * .07, 1),
            Traverse(-height * .08, 1))
        {
            SeaOnlyFallback = seaOnlyFallback,
            SeaEdge = seaOnlyFallback ? shoreFit : null,
            LeftDockInLane = HasDockInLane(-1),
            LeftClear = Traverse(0, -1),
            BackLeftClear = Traverse(height * .07, -1),
            ForwardLeftClear = Traverse(-height * .08, -1)
        };

        bool HasDockInLane(int side)
        {
            var firstX = feetX + side * width * 28 / 1920d;
            var lastX = feetX + side * width * 300 / 1920d;
            return Coverage(Math.Min(firstX, lastX), feetY - height * 100 / 1080d,
                Math.Max(firstX, lastX), feetY + height * 100 / 1080d, dock) >= .4;
        }

        bool Traverse(double vertical, int side)
        {
            var near = feetX + side * (int)(width * .035);
            var far = feetX + side * (int)(width * .12);
            var left = Math.Min(near, far);
            var right = Math.Max(near, far);
            var radius = Math.Max(2, height * .025);
            var distance = far - feetX;
            if (left < 0 || right > width || right - left < 3)
                return false;
            // Check every third of the swept path, including the space between the endpoints.
            for (var section = 0; section < 3; section++)
            {
                var area = 0;
                var sand = 0;
                var water = 0;
                var obstacles = 0;
                for (var x = left + (right - left) * section / 3; x < left + (right - left) * (section + 1) / 3; x++)
                {
                    var center = feetY + vertical * (x - feetX) / distance;
                    var first = (int)Math.Ceiling(center - radius);
                    var last = (int)Math.Floor(center + radius);
                    if (first < 0 || last >= height)
                        return false;
                    for (var y = first; y <= last; y++)
                    {
                        var value = mask[y * width + x];
                        area++;
                        if ((value & dock) != 0) obstacles++;
                        if (seaOnlyFallback)
                        {
                            if (IsLandwardPixel(x, y)) sand++;
                            else if ((value & sea) != 0) water++;
                        }
                        else
                        {
                            if ((value & beach) != 0) sand++;
                            else if ((value & sea) != 0) water++;
                        }
                    }
                }
                var minimumLand = seaOnlyFallback ? .9 : .55;
                if (area == 0 || sand < area * minimumLand || obstacles >= area * .01 || water >= area * .10)
                    return false;
            }
            return true;
        }

        bool Walkable(double x0, double y0, double x1, double y1) =>
            x0 >= 0 && y0 >= 0 && x1 <= width && y1 <= height &&
            (seaOnlyFallback ? LandCoverage(x0, y0, x1, y1) >= .9 : Coverage(x0, y0, x1, y1, beach) >= .55) &&
            Coverage(x0, y0, x1, y1, dock) < .01;

        double LandCoverage(double x0, double y0, double x1, double y1)
        {
            var left = Math.Clamp((int)x0, 0, width);
            var right = Math.Clamp((int)x1, 0, width);
            var top = Math.Clamp((int)y0, 0, height);
            var bottom = Math.Clamp((int)y1, 0, height);
            var area = (right - left) * (bottom - top);
            if (area <= 0)
                return 0;
            var land = 0;
            for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
                if (IsLandwardPixel(x, y))
                    land++;
            return (double)land / area;
        }

        bool IsLandwardPixel(int x, int y)
        {
            var edge = shoreFit!.Value;
            var edgeY = edge.Y + edge.Slope * (x - edge.X);
            var margin = Math.Max(2, height * .015);
            return y >= edgeY + margin && (mask[y * width + x] & (sea | dock)) == 0;
        }

        double Coverage(double x0, double y0, double x1, double y1, int bit)
        {
            var left = Math.Clamp((int)x0, 0, width);
            var right = Math.Clamp((int)x1, 0, width);
            var top = Math.Clamp((int)y0, 0, height);
            var bottom = Math.Clamp((int)y1, 0, height);
            var area = (right - left) * (bottom - top);
            if (area <= 0)
                return 0;
            var active = 0;
            for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
                if ((mask[y * width + x] & bit) != 0)
                    active++;
            return (double)active / area;
        }
    }

    private static (double Slope, double X, double Y)? Fit(List<(double X, double Y)> points, double minimumSpan)
    {
        if (points.Count < 6 || points[^1].X - points[0].X < minimumSpan)
            return null;
        var centerX = points.Average(point => point.X);
        var centerY = points.Average(point => point.Y);
        var denominator = points.Sum(point => Math.Pow(point.X - centerX, 2));
        var slope = points.Sum(point => (point.X - centerX) * (point.Y - centerY)) / denominator;
        return (slope, centerX, centerY);
    }

    private static (double Slope, double X, double Y)? FitSeaEdge(List<(double X, double Y)> points,
        double minimumSpan, double maximumResidual)
    {
        if (Fit(points, minimumSpan) is not { } initial)
            return null;
        var inliers = points.Where(point =>
            Math.Abs(point.Y - (initial.Y + initial.Slope * (point.X - initial.X))) <= maximumResidual).ToList();
        if (inliers.Count < Math.Max(6, Math.Ceiling(points.Count * .65)))
            return null;
        return Fit(inliers, minimumSpan);
    }
}

public readonly record struct CoastlineDecision(MovementKeys Keys, int Turn, string Phase, bool Stop = false,
    int HoldMilliseconds = 500)
{
    public bool DirectionChanged { get; init; }
    /// <summary>绕行码头流程（后退 / 侧移 / 前进 / 等待），这段不按 Shift 奔跑。</summary>
    public bool DockDetour { get; init; }
    /// <summary>卡住脱困流程（后退 / 前进找岸），这段不按 Shift 奔跑。</summary>
    public bool StuckRecovery { get; init; }
}
public enum CoastlineMotionState { Unknown, Moving, Stuck }

public sealed class CoastlinePatrol(CoastlineOptions options)
{
    private static readonly TimeSpan AutoReverseWindow = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AutoReverseCooldown = TimeSpan.FromSeconds(5);
    // 自动换向模式的绕码头节奏固定为 S 1.0s → A/D 2.0s → W 3.0s，三段走完立刻回到海岸巡线，不再等冷却。
    private static readonly TimeSpan AutoDockBack = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan AutoDockSide = TimeSpan.FromMilliseconds(2000);
    private static readonly TimeSpan AutoDockForward = TimeSpan.FromMilliseconds(3000);
    /// <summary>找不到海岸线时先原地小幅转向的时长。</summary>
    private static readonly TimeSpan CoastScanHold = TimeSpan.FromSeconds(4);
    /// <summary>原地找过之后左右扫描的时长；仍无海岸线才停止巡线。</summary>
    private static readonly TimeSpan CoastScanDuration = TimeSpan.FromSeconds(2);
    /// <summary>扫描时左右换向的周期（ms）。</summary>
    private const int CoastScanFlipMilliseconds = 500;
    /// <summary>扫描起始幅度（相对 TurnSpeed 的倍数）。</summary>
    private const double CoastScanStartRatio = .40;
    /// <summary>扫描幅度上限（相对 TurnSpeed 的倍数），随扫描进度线性增长到此值。</summary>
    private const double CoastScanMaxRatio = 2.0;
    private readonly Queue<(TimeSpan Time, bool Hit)> autoReverseSamples = [];
    private TimeSpan? dockSince;
    private TimeSpan? recoverSince;
    private TimeSpan? unresolvedSince;
    private TimeSpan? previousUpdate;
    private TimeSpan autoReverseCooldownUntil;
    private string? unresolvedPhase;
    private string recoverReason = "";
    private int recoverAttempts;
    private int idleFrames;
    private bool recoverSeekingShore;
    private CoastlineDirection activeDirection = options.Direction == CoastlineDirection.Auto
        ? CoastlineDirection.Left
        : options.Direction;
    private int dockHits;
    private int ready;
    private int turnDirection = -1;
    private bool steering;
    private bool autoReverseLatched;
    private bool pendingAutoReverse;
    private double? heading;

    // Pause navigation without discarding direction, signal history, or cooldown.
    public void ResetNavigation()
    {
        dockSince = null;
        unresolvedSince = null;
        previousUpdate = null;
        unresolvedPhase = null;
        recoverSince = null;
        recoverReason = "";
        recoverSeekingShore = false;
        recoverAttempts = 0;
        idleFrames = 0;
        dockHits = ready = 0;
        turnDirection = -1;
        steering = false;
        heading = null;
    }

    public CoastlineDecision Update(CoastlineObservation sample, TimeSpan now, bool safeMode, bool sprintHeld = false)
    {
        var interval = previousUpdate is { } previousTime ? (now - previousTime).TotalSeconds : .05;
        previousUpdate = now;
        // 脱困优先：后退 / 前进找岸期间不做转向、不参与换向与码头绕行；
        // 前方出现码头时把主动权交回码头绕行流程。
        if (recoverSince is { } recovering)
        {
            if (!sample.DockInLane && !sample.LeftDockInLane)
                return ContinueRecovery(recovering, sample, now);

            recoverSince = null;
            recoverSeekingShore = false;
            idleFrames = 0;
        }

        var autoReverseTriggered = options.Direction == CoastlineDirection.Auto &&
            ObserveAutoReverseSignal(sample.AutoReverseSignal, now);
        if (autoReverseTriggered && now >= autoReverseCooldownUntil)
        {
            if (dockSince is not null)
                pendingAutoReverse = true;
            else
                return ReverseDirection(now);
        }
        if (pendingAutoReverse && dockSince is null && now >= autoReverseCooldownUntil)
        {
            pendingAutoReverse = false;
            return ReverseDirection(now);
        }

        var stuck = !safeMode && sample.Motion == CoastlineMotionState.Stuck;
        var direction = activeDirection == CoastlineDirection.Left ? -1 : 1;
        var sideKey = direction < 0 ? MovementKeys.Left : MovementKeys.Right;
        var sideLabel = direction < 0 ? "左移" : "右移";
        var dockInLane = direction < 0 ? sample.LeftDockInLane : sample.DockInLane;
        var sideClear = direction < 0 ? sample.LeftClear : sample.RightClear;
        var backSideClear = direction < 0 ? sample.BackLeftClear : sample.BackRightClear;
        var forwardSideClear = direction < 0 ? sample.ForwardLeftClear : sample.ForwardRightClear;
        if (dockSince is { } start)
        {
            if (stuck)
                return new(MovementKeys.None, 0, "绕行码头时人物卡住", Stop: true) { DockDetour = true };
            // 自动换向模式用固定节奏（S 1.0s → A/D 2.0s → W 3.0s，无冷却）；手动左/右巡线仍读界面上的码头动作参数。
            var autoDock = options.Direction == CoastlineDirection.Auto;
            var backSeconds = autoDock ? AutoDockBack.TotalSeconds : options.DockBack;
            var sideSeconds = autoDock ? AutoDockSide.TotalSeconds : options.DockRight;
            var forwardSeconds = autoDock ? AutoDockForward.TotalSeconds : options.DockForward;
            var cooldownSeconds = autoDock ? 0 : options.DockCooldown;
            var elapsed = (now - start).TotalSeconds;
            if (elapsed < backSeconds)
                return new(MovementKeys.Back, 0, "绕行码头：后退") { DockDetour = true };
            if (elapsed < backSeconds + sideSeconds)
                return new(sideKey, 0, $"绕行码头：{sideLabel}") { DockDetour = true };
            if (elapsed < backSeconds + sideSeconds + forwardSeconds)
                return new(MovementKeys.Forward, 0, "绕行码头：前进") { DockDetour = true };
            if (elapsed < backSeconds + sideSeconds + forwardSeconds + cooldownSeconds)
                return new(MovementKeys.None, 0, "绕行码头：等待") { DockDetour = true };
            dockSince = null;
            dockHits = ready = 0;
            if (pendingAutoReverse)
            {
                pendingAutoReverse = false;
                return ReverseDirection(now);
            }
        }
        if (dockInLane)
        {
            if (++dockHits >= options.DockConfirm)
            {
                // 绕码头全程不允许奔跑：Shift 还按着就先松手，等物理状态确认为松开再开始后退。
                if (sprintHeld)
                    return new(MovementKeys.None, 0, "绕行码头：松开奔跑") { DockDetour = true };

                dockSince = now;
                unresolvedSince = null;
                return new(MovementKeys.Back, 0, "绕行码头：后退") { DockDetour = true };
            }
            return new(MovementKeys.None, 0, direction < 0 ? "确认左前方码头" : "确认右前方码头")
            {
                DockDetour = true
            };
        }
        dockHits = 0;
        // 人物推着不动（光流确认 2.5s 位移 <4px）或连续几帧算不出任何可走方向，都按卡住处理：
        // 先退出来，再往前顶，和绕码头一样不奔跑。
        if (stuck)
            return BeginRecovery(now, seekingShore: false, "人物卡住");
        if (sample.Heading is not { } observed)
        {
            ready = 0;
            heading = null;
            steering = false;
            return ScanForCoast();
        }
        // 看到海岸线就清零"找海岸"计时，避免短暂丢失后又立刻判失败。
        unresolvedSince = null;

        // TargetX 是“向右巡线”时的目标值。向左巡线时海岸线斜率符号相反，
        // 取补数（43 ↔ 57）才能让两个方向的贴海角度对称，否则一边贴海、一边爬岸。
        var target = (activeDirection == CoastlineDirection.Left
            ? 100 - options.TargetX
            : options.TargetX) / 100d;
        if (heading is { } previous && (previous - target) * (observed - target) < 0)
            heading = target;
        else
            heading = heading is { } last ? last + (observed - last) * .65 : observed;
        var error = heading.Value - target;
        var magnitude = Math.Abs(error);
        steering = magnitude > (steering && Math.Sign(error) == turnDirection ? .036 : .06);
        if (steering)
            turnDirection = Math.Sign(error);
        var correction = steering ? Turn(Math.Pow(Math.Clamp((magnitude - .036) / (.24 - .036), 0, 1), 2)) : 0;
        if (Math.Abs(error) > (sample.Gap.HasValue ? .17 : .24))
        {
            ready = 0;
            return Wait("调整面海方向", correction, 4);
        }
        if (++ready < 3)
            return new(MovementKeys.None, correction, "确认海岸方向");
        // 兜底：岸距超过目标岸距两倍时，忽略侧移组合与可走性筛选，只按 W 把人往岸边拉。
        if (sample.Gap is { } overGap && overGap > options.ShoreGap * 2)
            return new(MovementKeys.Forward, correction, "岸距过远：只按前进");
        var distanceCorrection = sample.Gap switch
        {
            { } gap when gap < options.ShoreGap - 35 => MovementKeys.Back,
            { } gap when gap > options.ShoreGap + 35 => MovementKeys.Forward,
            _ => MovementKeys.None
        };
        var move = distanceCorrection switch
        {
            MovementKeys.Back when backSideClear => MovementKeys.Back | sideKey,
            MovementKeys.Forward when forwardSideClear => MovementKeys.Forward | sideKey,
            _ when sideClear => sideKey,
            _ when backSideClear => MovementKeys.Back | sideKey,
            _ when forwardSideClear && distanceCorrection != MovementKeys.Back => MovementKeys.Forward | sideKey,
            MovementKeys.Back when sample.BackClear => MovementKeys.Back,
            MovementKeys.Forward when sample.ForwardClear => MovementKeys.Forward,
            _ => MovementKeys.None
        };
        unresolvedSince = null;
        if (move == MovementKeys.None)
        {
            // 方向对、也确认过了，却没有任何一条可走线路：这就是无提示的"原地卡住"。
            if (!safeMode && ++idleFrames >= Math.Max(1, options.StuckConfirm))
                return BeginRecovery(now, seekingShore: false, "无可走方向");

            return new(MovementKeys.None, correction, "沿海岸巡逻");
        }

        idleFrames = 0;
        recoverAttempts = 0;
        return new(move, correction, "沿海岸巡逻");

        int Turn(double fraction)
        {
            var speed = Math.Clamp(options.TurnSpeed, 200, 8000);
            var minimum = Math.Clamp(options.MinimumTurnSpeed, 200, speed);
            return turnDirection * (int)Math.Round(Math.Max(minimum, speed * fraction) * Math.Clamp(interval, .02, .15));
        }

        CoastlineDecision Wait(string phase, int angle, double seconds)
        {
            if (unresolvedPhase != phase || unresolvedSince is null)
                unresolvedSince = now;
            unresolvedPhase = phase;
            return !safeMode && now - unresolvedSince.Value >= TimeSpan.FromSeconds(seconds)
                ? new(MovementKeys.None, 0, phase, Stop: true)
                : new(MovementKeys.None, angle, phase);
        }

        // 没有海岸线：先原地小幅找 CoastScanHold，再左右扫描 CoastScanDuration（幅度递增），仍无就脱困。
        CoastlineDecision ScanForCoast()
        {
            if (unresolvedPhase is not ("寻找海岸" or "扫描海岸") || unresolvedSince is null)
                unresolvedSince = now;
            var elapsed = now - unresolvedSince.Value;
            if (elapsed < CoastScanHold)
            {
                unresolvedPhase = "寻找海岸";
                return new(MovementKeys.None, Turn(CoastScanStartRatio), "寻找海岸");
            }

            unresolvedPhase = "扫描海岸";
            var scanElapsed = elapsed - CoastScanHold;
            // 找 + 扫都看不到海岸：先脱困（后退再往前顶），而不是原地停线。
            if (scanElapsed >= CoastScanDuration)
                return safeMode
                    ? new(MovementKeys.None, 0, "扫描海岸")
                    : BeginRecovery(now, seekingShore: true, "找不到海岸");

            // 每 CoastScanFlipMilliseconds 换一次方向，幅度从 CoastScanStartRatio 线性涨到 CoastScanMaxRatio。
            var progress = Math.Clamp(scanElapsed.TotalMilliseconds / CoastScanDuration.TotalMilliseconds, 0, 1);
            var flip = (long)(scanElapsed.TotalMilliseconds / CoastScanFlipMilliseconds);
            var direction = flip % 2 == 0 ? 1 : -1;
            return new(MovementKeys.None,
                direction * Turn(CoastScanStartRatio + (CoastScanMaxRatio - CoastScanStartRatio) * progress),
                "扫描海岸");
        }
    }

    /// <summary>
    /// 卡住脱困：和绕码头一样是固定节奏，先按 S 退出一段，再按 W 往前顶；
    /// 因看不到海岸而脱困时，一旦重新看到海岸立刻收手。
    /// </summary>
    private CoastlineDecision BeginRecovery(TimeSpan now, bool seekingShore, string reason)
    {
        recoverSince = now;
        recoverSeekingShore = seekingShore;
        recoverReason = reason;
        idleFrames = 0;
        dockSince = null;
        dockHits = ready = 0;
        steering = false;
        heading = null;
        unresolvedSince = null;
        unresolvedPhase = null;
        return new(MovementKeys.Back, 0, $"卡住脱困：后退（{reason}）") { StuckRecovery = true };
    }

    private CoastlineDecision ContinueRecovery(TimeSpan started, in CoastlineObservation sample, TimeSpan now)
    {
        var backSeconds = Math.Clamp(options.RecoverBack, 0, 10);
        var forwardSeconds = Math.Clamp(options.RecoverForward, .5, 15);
        var elapsed = (now - started).TotalSeconds;
        if (elapsed < backSeconds)
            return new(MovementKeys.Back, 0, $"卡住脱困：后退（{recoverReason}）") { StuckRecovery = true };

        if (recoverSeekingShore && sample.Heading.HasValue)
            return EndRecovery($"卡住脱困：找到海岸（{recoverReason}）", found: true);

        if (elapsed - backSeconds >= forwardSeconds)
        {
            var giveUp = ++recoverAttempts >= Math.Max(1, options.RecoverAttempts);
            return EndRecovery(giveUp ? "卡住脱困失败：停止巡线" : $"卡住脱困：恢复巡线（{recoverReason}）",
                found: false, stop: giveUp);
        }

        return new(MovementKeys.Forward, 0,
            recoverSeekingShore ? "卡住脱困：前进找岸" : "卡住脱困：前进") { StuckRecovery = true };
    }

    private CoastlineDecision EndRecovery(string phase, bool found, bool stop = false)
    {
        recoverSince = null;
        recoverSeekingShore = false;
        idleFrames = 0;
        dockHits = ready = 0;
        steering = false;
        heading = null;
        unresolvedSince = null;
        unresolvedPhase = null;
        if (found)
            recoverAttempts = 0;
        return new(MovementKeys.None, 0, phase, Stop: stop) { StuckRecovery = true };
    }

    private bool ObserveAutoReverseSignal(bool hit, TimeSpan now)
    {
        autoReverseSamples.Enqueue((now, hit));
        while (autoReverseSamples.TryPeek(out var oldest) && now - oldest.Time > AutoReverseWindow)
            autoReverseSamples.Dequeue();

        var observations = autoReverseSamples.Count;
        var hits = autoReverseSamples.Count(sample => sample.Hit);
        var triggered = observations >= 5 && hits >= 3 && hits * 2 > observations;
        if (!triggered)
            autoReverseLatched = false;
        if (triggered && !autoReverseLatched)
        {
            autoReverseLatched = true;
            return true;
        }
        return false;
    }

    private CoastlineDecision ReverseDirection(TimeSpan now)
    {
        activeDirection = activeDirection == CoastlineDirection.Left
            ? CoastlineDirection.Right
            : CoastlineDirection.Left;
        autoReverseCooldownUntil = now + AutoReverseCooldown;
        heading = null;
        ready = dockHits = 0;
        steering = false;
        unresolvedSince = null;
        unresolvedPhase = null;
        var label = activeDirection == CoastlineDirection.Left ? "向左" : "向右";
        return new(MovementKeys.None, 0, $"海岸巡路自动换向：{label}，重新确认海岸")
        {
            DirectionChanged = true
        };
    }
}
