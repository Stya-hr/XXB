using System.IO;
using OpenCvSharp;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;

namespace XXB.Windows.Inference;

internal readonly record struct ImageSearchHit(int X, int Y, int Width, int Height, double Score, double Scale);

internal sealed class FishingImageSearch : IDisposable
{
    private const int MinimumScalePercent = 70;
    private const int MaximumScalePercent = 150;
    private const int ScaleStepPercent = 5;
    private const int CoarseStepPercent = 25;
    private const double CoarseScale = .25;
    private const int RefinementCandidateLimit = 8;
    private const int MaximumTemplateDimension = 8192;
    private const long MaximumTemplatePixels = 16 * 1024 * 1024;
    private const long MaximumVariantPixels = 32 * 1024 * 1024;

    private sealed record TemplateVariant(Mat Image, Mat? Mask, int OpaquePixels, bool UsesSquaredDifference, double Scale);
    private readonly record struct MatchResult(int X, int Y, double Score);
    private readonly record struct Candidate(int X, int Y, double Score, double Scale);

    private readonly TemplateVariant[] variants;
    private readonly TemplateVariant[] boundaryVariants;
    private readonly TemplateVariant[] coarseVariants;
    private readonly int similarity;

    public FishingImageSearch(byte[] encoded, ImageSearchOptions options, bool useAlpha = true)
    {
        similarity = Math.Clamp(options.Similarity, 0, 100);
        using var decoded = Cv2.ImDecode(encoded, ImreadModes.Unchanged);
        if (decoded.Empty() || decoded.Depth() != MatType.CV_8U ||
            decoded.Channels() is not (1 or 3 or 4))
            throw new InvalidDataException("模板图片无法读取或格式不受支持。");
        ValidateTemplateSize(decoded.Width, decoded.Height);

        var matchAlpha = useAlpha && decoded.Channels() == 4;
        var created = new List<TemplateVariant>();
        var createdBoundary = new List<TemplateVariant>();
        var coarse = new List<TemplateVariant>();
        try
        {
            var scales = Enumerable.Range(MinimumScalePercent - ScaleStepPercent,
                    MaximumScalePercent - MinimumScalePercent + ScaleStepPercent * 2 + 1)
                .Where(percent => percent % ScaleStepPercent == 0)
                .OrderBy(percent => Math.Abs(percent - 100))
                .ThenBy(percent => percent)
                .Select(percent =>
                {
                    var scale = percent / 100d;
                    return (Scale: scale,
                        Width: Math.Max(1, (int)Math.Round(decoded.Width * scale)),
                        Height: Math.Max(1, (int)Math.Round(decoded.Height * scale)));
                })
                .DistinctBy(item => (item.Width, item.Height))
                .ToArray();
            var totalVariantPixels = scales.Sum(item => (long)item.Width * item.Height);
            if (totalVariantPixels > MaximumVariantPixels)
                throw new InvalidDataException("模板缩放版本总尺寸超出限制。");

            foreach (var variantSize in scales)
            {
                var scale = variantSize.Scale;
                var width = variantSize.Width;
                var height = variantSize.Height;

                using var resized = new Mat();
                if (width == decoded.Width && height == decoded.Height)
                    decoded.CopyTo(resized);
                else
                    Cv2.Resize(decoded, resized, new Size(width, height), 0, 0,
                        scale < 1 ? InterpolationFlags.Area : InterpolationFlags.Cubic);

                using var bgr = new Mat();
                switch (resized.Channels())
                {
                    case 1:
                        Cv2.CvtColor(resized, bgr, ColorConversionCodes.GRAY2BGR);
                        break;
                    case 3:
                        resized.CopyTo(bgr);
                        break;
                    case 4:
                        Cv2.CvtColor(resized, bgr, ColorConversionCodes.BGRA2BGR);
                        break;
                }

                Mat? mask = null;
                var opaquePixels = width * height;
                if (matchAlpha)
                {
                    using var channel = new Mat();
                    using var binary = new Mat();
                    Cv2.ExtractChannel(resized, channel, 3);
                    Cv2.Threshold(channel, binary, 127, 255, ThresholdTypes.Binary);
                    opaquePixels = Cv2.CountNonZero(binary);
                    if (opaquePixels == 0)
                        continue;
                    if (opaquePixels != width * height)
                        mask = binary.Clone();
                }

                Cv2.MeanStdDev(bgr, out _, out var deviation);
                var usesSquaredDifference = mask is not null ||
                    deviation.Val0 + deviation.Val1 + deviation.Val2 < 1e-6;
                var target = scale * 100 < MinimumScalePercent || scale * 100 > MaximumScalePercent
                    ? createdBoundary
                    : created;
                target.Add(new(bgr.Clone(), mask, opaquePixels, usesSquaredDifference, scale));
            }

            if (created.Count == 0)
                throw new InvalidDataException("模板没有可匹配的像素。");

            foreach (var variant in created.Where(item =>
                Math.Round(item.Scale * 100) % CoarseStepPercent == 0))
                if (Downsample(variant, CoarseScale) is { } coarseVariant)
                    coarse.Add(coarseVariant);

            variants = [.. created];
            boundaryVariants = [.. createdBoundary];
            coarseVariants = [.. coarse];
        }
        catch
        {
            DisposeVariants(created);
            DisposeVariants(createdBoundary);
            DisposeVariants(coarse);
            throw;
        }
    }

    private static void ValidateTemplateSize(int width, int height)
    {
        if (width > MaximumTemplateDimension || height > MaximumTemplateDimension ||
            (long)width * height > MaximumTemplatePixels)
            throw new InvalidDataException("模板图片尺寸超出限制。");
    }

    private static TemplateVariant? Downsample(TemplateVariant variant, double scale)
    {
        var width = Math.Max(1, (int)Math.Round(variant.Image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(variant.Image.Height * scale));
        var image = new Mat();
        Cv2.Resize(variant.Image, image, new Size(width, height), 0, 0, InterpolationFlags.Area);

        Mat? mask = null;
        var opaquePixels = width * height;
        if (variant.Mask is not null)
        {
            using var resizedMask = new Mat();
            using var binaryMask = new Mat();
            Cv2.Resize(variant.Mask, resizedMask, new Size(width, height), 0, 0, InterpolationFlags.Area);
            Cv2.Threshold(resizedMask, binaryMask, 0, 255, ThresholdTypes.Binary);
            opaquePixels = Cv2.CountNonZero(binaryMask);
            if (opaquePixels == 0)
            {
                image.Dispose();
                return null;
            }
            if (opaquePixels > 0 && opaquePixels != width * height)
                mask = binaryMask.Clone();
        }

        Cv2.MeanStdDev(image, out _, out var deviation);
        var usesSquaredDifference = mask is not null ||
            deviation.Val0 + deviation.Val1 + deviation.Val2 < 1e-6;
        return new(image, mask, opaquePixels, usesSquaredDifference, variant.Scale);
    }

    internal static Rect SearchBounds(WindowRegion region, int frameWidth, int frameHeight)
    {
        region = region.Normalize();
        var left = (int)((long)region.X * frameWidth / WindowRegion.ReferenceWidth);
        var top = (int)((long)region.Y * frameHeight / WindowRegion.ReferenceHeight);
        var right = (int)(((long)region.Right * frameWidth + WindowRegion.ReferenceWidth - 1) / WindowRegion.ReferenceWidth);
        var bottom = (int)(((long)region.Bottom * frameHeight + WindowRegion.ReferenceHeight - 1) / WindowRegion.ReferenceHeight);
        return new(left, top, right - left, bottom - top);
    }

    public ImageSearchHit? Find(Mat frame, WindowRegion referenceRegion)
    {
        var bounds = SearchBounds(referenceRegion, frame.Width, frame.Height);
        if (frame.Empty() || bounds.Width <= 0 || bounds.Height <= 0)
            return null;

        using var cropped = new Mat(frame, bounds);
        using var bgr = new Mat();
        var image = cropped;
        if (cropped.Channels() == 4)
        {
            Cv2.CvtColor(cropped, bgr, ColorConversionCodes.BGRA2BGR);
            image = bgr;
        }

        var coarseWidth = Math.Max(1, (int)Math.Round(image.Width * CoarseScale));
        var coarseHeight = Math.Max(1, (int)Math.Round(image.Height * CoarseScale));
        using var coarseImage = new Mat();
        Cv2.Resize(image, coarseImage, new Size(coarseWidth, coarseHeight), 0, 0, InterpolationFlags.Area);

        var candidates = new List<Candidate>(coarseVariants.Length);
        var coarseScaleX = coarseWidth / (double)image.Width;
        var coarseScaleY = coarseHeight / (double)image.Height;
        var exactScaleVariant = coarseVariants.FirstOrDefault(item => Math.Abs(item.Scale - 1) < 1e-7);
        Candidate? exactScaleCandidate = null;
        ImageSearchHit? best = null;
        if (exactScaleVariant is not null && Match(coarseImage, exactScaleVariant) is { } exactMatch)
        {
            exactScaleCandidate = new(exactMatch.X, exactMatch.Y, exactMatch.Score, exactScaleVariant.Scale);
            var exactVariant = variants.First(item => Math.Abs(item.Scale - 1) < 1e-7);
            best = Refine(image, bounds, coarseScaleX, coarseScaleY, exactScaleCandidate.Value, [exactVariant]);
            if (best is { } exactHit && exactHit.Score >= 1 - 1e-7)
                return exactHit;
            candidates.Add(exactScaleCandidate.Value);
        }

        foreach (var variant in coarseVariants)
        {
            if (Math.Abs(variant.Scale - 1) < 1e-7)
                continue;
            var match = Match(coarseImage, variant);
            if (match is { } hit)
                candidates.Add(new(hit.X, hit.Y, hit.Score, variant.Scale));
        }
        if (candidates.Count == 0)
            return null;

        foreach (var candidate in candidates.OrderByDescending(item => item.Score).Take(RefinementCandidateLimit))
        {
            var candidateVariants = variants.Where(item => Math.Abs(item.Scale - candidate.Scale) <= .12501);
            if (exactScaleCandidate == candidate)
                candidateVariants = candidateVariants.Where(item => Math.Abs(item.Scale - 1) >= 1e-7);
            var refined = Refine(image, bounds, coarseScaleX, coarseScaleY, candidate, candidateVariants);
            if (refined is { } hit && (best is null || hit.Score > best.Value.Score))
                best = hit;

            if (best is { Score: >= 0.9999999 })
                break;
        }

        if (best is not { } result || result.Score < similarity / 100d)
            return null;

        var boundaryScale = Math.Abs(result.Scale - MinimumScalePercent / 100d) < 1e-7
            ? (MinimumScalePercent - ScaleStepPercent) / 100d
            : Math.Abs(result.Scale - MaximumScalePercent / 100d) < 1e-7
                ? (MaximumScalePercent + ScaleStepPercent) / 100d
                : 0;
        if (boundaryScale == 0)
            return result;

        var boundaryVariant = boundaryVariants.FirstOrDefault(item => Math.Abs(item.Scale - boundaryScale) < 1e-7);
        if (boundaryVariant is null)
            return result;

        var boundaryCandidate = new Candidate(
            (int)Math.Round((result.X - bounds.X) * coarseScaleX),
            (int)Math.Round((result.Y - bounds.Y) * coarseScaleY),
            result.Score, result.Scale);
        var outsideHit = Refine(image, bounds, coarseScaleX, coarseScaleY, boundaryCandidate, [boundaryVariant]);
        return outsideHit is { } outside && outside.Score > result.Score + 1e-5 ? null : result;
    }

    private ImageSearchHit? Refine(Mat image, Rect bounds, double coarseScaleX, double coarseScaleY,
        Candidate candidate, IEnumerable<TemplateVariant> candidateVariants)
    {
        var nativeVariant = variants.First(item => Math.Abs(item.Scale - 1) < 1e-7);
        var centerX = (int)Math.Round(candidate.X / coarseScaleX);
        var centerY = (int)Math.Round(candidate.Y / coarseScaleY);
        var expectedWidth = (int)Math.Round(nativeVariant.Image.Width * candidate.Scale);
        var expectedHeight = (int)Math.Round(nativeVariant.Image.Height * candidate.Scale);
        var margin = Math.Max(12, (int)Math.Ceiling(Math.Max(expectedWidth, expectedHeight) * .15));
        var left = Math.Max(0, centerX - margin);
        var top = Math.Max(0, centerY - margin);
        var right = Math.Min(image.Width, centerX + expectedWidth + margin + 1);
        var bottom = Math.Min(image.Height, centerY + expectedHeight + margin + 1);
        if (right <= left || bottom <= top)
            return null;

        using var local = new Mat(image, new Rect(left, top, right - left, bottom - top));
        ImageSearchHit? best = null;
        foreach (var variant in candidateVariants)
        {
            var match = Match(local, variant);
            if (match is not { } hit)
                continue;

            if (best is null || hit.Score > best.Value.Score)
                best = new(bounds.X + left + hit.X, bounds.Y + top + hit.Y,
                    variant.Image.Width, variant.Image.Height, hit.Score, variant.Scale);
            if (hit.Score >= 1 - 1e-7)
                break;
        }
        return best;
    }

    private static MatchResult? Match(Mat image, TemplateVariant variant)
    {
        if (variant.Image.Width > image.Width || variant.Image.Height > image.Height)
            return null;

        using var result = new Mat();
        var mode = variant.UsesSquaredDifference
            ? TemplateMatchModes.SqDiff
            : TemplateMatchModes.CCoeffNormed;
        if (variant.Mask is null)
            Cv2.MatchTemplate(image, variant.Image, result, mode);
        else
            Cv2.MatchTemplate(image, variant.Image, result, mode, variant.Mask);

        Cv2.MinMaxLoc(result, out var minimum, out var maximum, out var min, out var max);
        var score = variant.UsesSquaredDifference
            ? 1 - Math.Sqrt(Math.Max(minimum, 0) / (3d * variant.OpaquePixels)) / 255
            : maximum;
        return new(variant.UsesSquaredDifference ? min.X : max.X,
            variant.UsesSquaredDifference ? min.Y : max.Y,
            Math.Clamp(score, 0, 1));
    }

    private static void DisposeVariants(IEnumerable<TemplateVariant> values)
    {
        foreach (var variant in values)
        {
            variant.Mask?.Dispose();
            variant.Image.Dispose();
        }
    }

    public void Dispose()
    {
        DisposeVariants(variants);
        DisposeVariants(boundaryVariants);
        DisposeVariants(coarseVariants);
    }
}
