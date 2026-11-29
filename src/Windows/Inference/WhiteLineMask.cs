using OpenCvSharp;
using XXB.Core.Fishing;

namespace XXB.Windows.Inference;

public static class WhiteLineMask
{
    public static WhiteLineSample? Sample(byte[] pixels, int width, int left, int top, WhiteLineOptions options, int radius,
        List<FishingPoint>? previewPoints = null)
    {
        if (!pixels.Contains((byte)1))
            return null;
        var height = pixels.Length / width;
        using var mask = Mat.FromPixelData(height, width, MatType.CV_8UC1, pixels);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
        labels.GetArray(out int[] components);
        var thickness = new float[count];
        if (options.MaximumHalfWidth > 0)
        {
            using var distances = new Mat();
            Cv2.DistanceTransform(mask, distances, DistanceTypes.L2, DistanceTransformMasks.Mask5);
            distances.GetArray(out float[] radii);
            for (var i = 0; i < components.Length; i++)
                thickness[components[i]] = Math.Max(thickness[components[i]], radii[i]);
        }
        var candidates = Enumerable.Range(1, count - 1)
            .Where(label => stats.At<int>(label, 4) >= 50 &&
                (options.MaximumHalfWidth == 0 || thickness[label] < options.MaximumHalfWidth))
            .ToArray();
        if (options.MinimumRadialSpan > 0)
        {
            var spans = candidates.ToDictionary(label => label, _ => new List<double>());
            for (var i = 0; i < components.Length; i++)
            {
                if (!spans.TryGetValue(components[i], out var distances))
                    continue;
                var dx = left + i % width - options.FeetX;
                var dy = top + i / width - options.FeetY;
                distances.Add(Math.Sqrt(dx * dx + dy * dy));
            }
            candidates = candidates.Where(label =>
            {
                var distances = spans[label];
                distances.Sort();
                return Percentile(distances, 0.9) - Percentile(distances, 0.1) >= options.MinimumRadialSpan;
            }).ToArray();
        }
        var keep = candidates.OrderByDescending(label => stats.At<int>(label, 4)).ThenByDescending(label => label)
            .Take(options.TopComponents == 0 ? candidates.Length : options.TopComponents).ToHashSet();

        var hits = 0;
        long sumX = 0, sumY = 0;
        var close = false;
        for (var i = 0; i < components.Length; i++)
        {
            if (!keep.Contains(components[i]))
                continue;
            var dx = left + i % width - options.FeetX;
            var dy = top + i / width - options.FeetY;
            var squared = dx * dx + dy * dy;
            if (dy < 0 || squared < options.InnerRadius * options.InnerRadius || squared > radius * radius ||
                Math.Abs(dx) <= options.FeetGap && dy <= options.FeetGap ||
                Math.Atan2(dy, dx) * 180 / Math.PI < 180 - options.Arc)
                continue;
            hits++;
            if (previewPoints is not null && hits % 12 == 1 && previewPoints.Count < 700)
                previewPoints.Add(new(left + i % width, top + i / width, 0));
            sumX += dx;
            sumY += dy;
            close |= squared <= options.OuterRadius * options.OuterRadius;
        }
        return hits < options.MinimumPoints ? null : new WhiteLineSample(Math.Atan2(sumY, sumX) * 180 / Math.PI, close);
    }

    private static double Percentile(List<double> sorted, double fraction)
    {
        var index = (sorted.Count - 1) * fraction;
        var low = (int)index;
        return sorted[low] + (sorted[(int)Math.Ceiling(index)] - sorted[low]) * (index - low);
    }
}
