namespace XXB.Core.Fishing;

public enum PatrolMethod { WhiteLine, Coastline }

public sealed record CoastlineOptions(string Model = "", int Confidence = 35, int MaskThreshold = 50,
    int TargetX = 50, int ShoreGap = 120, double DockBack = 1.5, double DockRight = 3, double DockForward = 3,
    double DockCooldown = 3, int DockConfirm = 3, int TurnSpeed = 1000, int MinimumTurnSpeed = 1500,
    bool AllowSeaOnlyNavigation = false);

public readonly record struct CoastlineObservation(double? Heading, double? Gap, bool DockInLane,
    bool Footing, bool RightClear, bool BackClear, bool ForwardClear,
    bool BackRightClear = false, bool ForwardRightClear = false, CoastlineMotionState Motion = CoastlineMotionState.Unknown)
{
    public bool SeaOnlyFallback { get; init; }
    public (double Slope, double X, double Y)? SeaEdge { get; init; }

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
        var dockInLane = Coverage(feetX + width * 28 / 1920d, feetY - height * 100 / 1080d,
            feetX + width * 300 / 1920d, feetY + height * 100 / 1080d, dock) >= .4;
        return new(heading, gap, dockInLane, footing,
            Traverse(0),
            Walkable(footLeft, feetY + height * .025, footRight, feetY + height * .09),
            Walkable(footLeft, feetY - height * .12, footRight, feetY - height * .04),
            Traverse(height * .07),
            Traverse(-height * .08))
        {
            SeaOnlyFallback = seaOnlyFallback,
            SeaEdge = seaOnlyFallback ? shoreFit : null
        };

        bool Traverse(double vertical)
        {
            var left = feetX + (int)(width * .035);
            var right = feetX + (int)(width * .12);
            var radius = Math.Max(2, height * .025);
            var distance = Math.Max(1, right - feetX);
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
    int HoldMilliseconds = 500);
public enum CoastlineMotionState { Unknown, Moving, Stuck }

public sealed class CoastlinePatrol(CoastlineOptions options)
{
    private TimeSpan? dockSince;
    private TimeSpan? unresolvedSince;
    private TimeSpan? previousUpdate;
    private TimeSpan? recoveryUntil;
    private string? unresolvedPhase;
    private int dockHits;
    private int ready;
    private int recoveries;
    private int turnDirection = -1;
    private bool steering;
    private double? heading;

    public CoastlineDecision Update(CoastlineObservation sample, TimeSpan now, bool safeMode)
    {
        var interval = previousUpdate is { } previousTime ? (now - previousTime).TotalSeconds : .05;
        previousUpdate = now;
        var stuck = !safeMode && sample.Motion == CoastlineMotionState.Stuck;
        if (dockSince is { } start)
        {
            if (stuck)
                return new(MovementKeys.None, 0, "绕行码头时人物卡住", Stop: true);
            var elapsed = (now - start).TotalSeconds;
            if (elapsed < options.DockBack)
                return new(MovementKeys.Back, 0, "绕行码头：后退");
            if (elapsed < options.DockBack + options.DockRight)
                return new(MovementKeys.Right, 0, "绕行码头：右移");
            if (elapsed < options.DockBack + options.DockRight + options.DockForward)
                return new(MovementKeys.Forward, 0, "绕行码头：前进");
            if (elapsed < options.DockBack + options.DockRight + options.DockForward + options.DockCooldown)
                return new(MovementKeys.None, 0, "绕行码头：等待");
            dockSince = null;
            dockHits = ready = 0;
        }
        if (recoveryUntil is { } until)
        {
            if (!sample.BackClear && !safeMode)
                return new(MovementKeys.None, 0, "脱困的后退通道受阻", Stop: true);
            if (now < until && !safeMode)
                return new(MovementKeys.Back, 0, "后退脱困", HoldMilliseconds: (int)Math.Ceiling((until - now).TotalMilliseconds));
            recoveryUntil = null;
            heading = null;
            ready = 0;
            return new(MovementKeys.None, 0, "重新确认海岸");
        }
        if (sample.Motion == CoastlineMotionState.Moving)
            recoveries = 0;
        if (sample.DockInLane)
        {
            if (++dockHits >= options.DockConfirm)
            {
                dockSince = now;
                unresolvedSince = null;
                return new(MovementKeys.Back, 0, "绕行码头：后退");
            }
            return new(MovementKeys.None, 0, "确认右前方码头");
        }
        dockHits = 0;
        if (sample.Heading is not { } observed)
        {
            ready = 0;
            heading = null;
            steering = false;
            return Wait("寻找海岸", Turn(.30), 4);
        }

        var target = options.TargetX / 100d;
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
        if (!sample.Footing)
            return Wait("等待可走沙滩", 0, 1);
        if (stuck)
        {
            if (!sample.BackClear || recoveries >= 2)
                return new(MovementKeys.None, 0, "人物卡住且无法安全脱困", Stop: true);
            recoveries++;
            recoveryUntil = now + TimeSpan.FromSeconds(.35);
            return new(MovementKeys.Back, 0, "后退脱困", HoldMilliseconds: 350);
        }
        var distanceCorrection = sample.Gap switch
        {
            { } gap when gap < options.ShoreGap - 35 => MovementKeys.Back,
            { } gap when gap > options.ShoreGap + 35 => MovementKeys.Forward,
            _ => MovementKeys.None
        };
        var move = distanceCorrection switch
        {
            MovementKeys.Back when sample.BackRightClear => MovementKeys.Back | MovementKeys.Right,
            MovementKeys.Forward when sample.ForwardRightClear => MovementKeys.Forward | MovementKeys.Right,
            _ when sample.RightClear => MovementKeys.Right,
            _ when sample.BackRightClear => MovementKeys.Back | MovementKeys.Right,
            _ when sample.ForwardRightClear && distanceCorrection != MovementKeys.Back => MovementKeys.Forward | MovementKeys.Right,
            MovementKeys.Back when sample.BackClear => MovementKeys.Back,
            MovementKeys.Forward when sample.ForwardClear => MovementKeys.Forward,
            _ => MovementKeys.None
        };
        if (move == MovementKeys.None)
            return Wait("等待可走线路", correction, 3);
        unresolvedSince = null;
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
    }
}
