using System.Diagnostics;

namespace XXB.Core.Fishing;

public enum ScaleCalibrationStage
{
    WaitingForFloat,
    WaitingForFishAndFloat,
    MeasuringHorizontal,
    MeasuringVertical
}

public static class ScaleCalibration
{
    public static async Task<(double? X, double? Y)> MeasureAsync(
        Func<CancellationToken, Task<(FishingPoint? Fish, FishingPoint? Float)>> detect,
        Action<int, int> move, Action beginDrag, Action<ScaleCalibrationStage>? stageChanged,
        CancellationToken cancellationToken)
    {
        stageChanged?.Invoke(ScaleCalibrationStage.WaitingForFloat);
        await WaitForAsync(pair => pair.Float.HasValue, TimeSpan.FromSeconds(5),
            "5 秒内未检测到水漂。");
        stageChanged?.Invoke(ScaleCalibrationStage.WaitingForFishAndFloat);
        await WaitForAsync(pair => pair.Fish.HasValue && pair.Float.HasValue, TimeSpan.FromSeconds(10),
            "10 秒内未同时检测到鱼和水漂。");
        beginDrag();
        stageChanged?.Invoke(ScaleCalibrationStage.MeasuringHorizontal);
        var horizontal = await MeasureAxisAsync(horizontal: true);
        stageChanged?.Invoke(ScaleCalibrationStage.MeasuringVertical);
        var vertical = await MeasureAxisAsync(horizontal: false);
        return (horizontal, vertical);

        async Task WaitForAsync(Func<(FishingPoint? Fish, FishingPoint? Float), bool> ready, TimeSpan timeout, string error)
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < timeout)
            {
                if (ready(await detect(cancellationToken)))
                    return;
                await Task.Delay(100, cancellationToken);
            }
            throw new InvalidOperationException(error);
        }

        async Task<double?> MeasureAxisAsync(bool horizontal)
        {
            var readings = new List<double>();
            foreach (var magnitude in new[] { 200, 400, 800 })
            foreach (var direction in new[] { 1, -1, 1, -1 })
            {
                var before = await TakeSampleAsync();
                if (before is not { } start || start.X * start.X + start.Y * start.Y < 80 * 80)
                    continue;
                var axis = horizontal ? start.X : start.Y;
                var counts = magnitude * (axis < 0 ? -1 : 1) * direction;
                var sent = 0;
                for (var step = 1; step <= 10; step++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var target = counts * step / 10;
                    move(horizontal ? target - sent : 0, horizontal ? 0 : target - sent);
                    sent = target;
                    await Task.Delay(20, cancellationToken);
                }
                await WaitForSettleAsync();
                if (await TakeSampleAsync() is not { } end)
                    continue;
                var delta = (horizontal ? end.X : end.Y) - axis;
                if (Math.Abs(delta) >= 5 && delta * counts < 0)
                    readings.Add(magnitude / Math.Abs(delta));
            }
            return RecommendedScale(readings);
        }

        async Task<(double X, double Y)?> GapAsync()
        {
            var (fish, bobber) = await detect(cancellationToken);
            return fish is { } target && bobber is { } current ? (target.X - current.X, target.Y - current.Y) : null;
        }

        async Task<(double X, double Y)?> TakeSampleAsync()
        {
            var x = new List<double>();
            var y = new List<double>();
            for (var sample = 0; sample < 3; sample++)
            {
                if (await GapAsync() is { } gap)
                {
                    x.Add(gap.X);
                    y.Add(gap.Y);
                }
                await Task.Delay(30, cancellationToken);
            }
            return x.Count < 2 ? null : (Percentile(x.Order().ToArray(), 0.5), Percentile(y.Order().ToArray(), 0.5));
        }

        async Task WaitForSettleAsync()
        {
            var timer = Stopwatch.StartNew();
            (double X, double Y)? previous = null;
            while (timer.Elapsed < TimeSpan.FromSeconds(1))
            {
                var current = await GapAsync();
                if (current is { } next && previous is { } last &&
                    Math.Abs(next.X - last.X) < 2 && Math.Abs(next.Y - last.Y) < 2)
                    return;
                previous = current;
                await Task.Delay(50, cancellationToken);
            }
        }
    }

    public static double? RecommendedScale(IEnumerable<double> readings)
    {
        var values = readings.Where(value => double.IsFinite(value) && value is >= 0.1 and <= 20).Order().ToArray();
        if (values.Length == 0)
            return null;
        var lower = Percentile(values, 0.25);
        var upper = Percentile(values, 0.75);
        var spread = (upper - lower) * 1.5;
        var retained = spread > 0 ? values.Where(value => value >= lower - spread && value <= upper + spread).ToArray() : values;
        return Math.Round(Percentile(retained, 0.5), 2);
    }

    private static double Percentile(double[] values, double fraction)
    {
        var index = (values.Length - 1) * fraction;
        var lower = (int)index;
        return values[lower] + (index - lower) * (values[(int)Math.Ceiling(index)] - values[lower]);
    }
}
