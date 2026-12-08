using System.IO;
using OpenCvSharp;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;
using XXB.Windows.Capture;
using XXB.Windows.Storage;
using XXB.Windows.Ocr;

namespace XXB.Windows.Inference;

public sealed class FishingVision : IDisposable
{
    private readonly ReelVisionOptions options;
    private readonly NewCatchDialogueTracker newCatchDialogue = new();
    private PaddleTextRecognizer? textRecognizer;
    public static readonly WindowRegion ToolLabelRegion = new(1774, 885, 114, 60);
    public static readonly WindowRegion NewCatchRegion = new(422, 734, 1075, 335);
    private const int NewCatchDetectionDimension = 960;
    private readonly Dictionary<FishingImageSlot, FishingImageSearch> searches = [];

    public FishingVision(string directory, ReelVisionOptions? settings = null,
        bool reelEnabled = true, string? dataDirectory = null,
        string? ocrDirectory = null, bool toolDetectionEnabled = false)
    {
        options = settings ?? new();
        if (!reelEnabled && !toolDetectionEnabled)
            return;
        ocrDirectory ??= Path.Combine(AppContext.BaseDirectory, "assets", "ocr");
        try
        {
            var searchableSlots = new List<FishingImageSlot>(2);
            if (reelEnabled)
                searchableSlots.Add(FishingImageSlot.Bite);
            if (reelEnabled || toolDetectionEnabled)
                searchableSlots.Add(FishingImageSlot.Tool);

            if (searchableSlots.Count > 0)
            {
                var assets = new FishingImageAssets(directory, dataDirectory);
                foreach (var slot in searchableSlots)
                {
                    var config = options.ImageSearch(slot);
                    if (slot == FishingImageSlot.Tool)
                        config = config with { ColorMatch = false };
                    searches.Add(slot, new(assets.Read(slot, config.Asset), config, config.Asset is not null));
                }
            }
            if (reelEnabled)
                textRecognizer = new PaddleTextRecognizer(ocrDirectory);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static WindowRegion SearchRegion(FishingImageSlot slot, ReelVisionOptions options) => slot switch
    {
        FishingImageSlot.Bite => options.BiteRegion,
        FishingImageSlot.Tool => ToolLabelRegion,
        _ => NewCatchRegion
    };

    internal static Mat ReferenceImage(CapturedFrame frame)
    {
        using var source = NativeImage(frame);
        return ReferenceImage(source);
    }

    internal static Mat NativeImage(CapturedFrame frame) =>
        CapturedFrameMat.Create(frame);

    private static Mat ReferenceImage(Mat source)
    {
        using var scaled = new Mat();
        Cv2.Resize(source, scaled, new Size(WindowRegion.ReferenceWidth, WindowRegion.ReferenceHeight));
        var bgr = new Mat();
        Cv2.CvtColor(scaled, bgr, ColorConversionCodes.BGRA2BGR);
        return bgr;
    }

    public FishingFrame Observe(CapturedFrame frame, FishingStage stage, FishingPoint? fish, FishingPoint? bobber,
        bool listenForBite = false)
    {
        if (stage != FishingStage.Reel)
            newCatchDialogue.Reset();
        if (stage is not (FishingStage.Bite or FishingStage.Reel) && !listenForBite)
            return new(fish, bobber, false, false, false);
        var reeling = stage == FishingStage.Reel;
        var checkingBite = !reeling && (stage == FishingStage.Bite || listenForBite);
        using var native = NativeImage(frame);
        if (!reeling)
        {
            return new(fish, bobber, checkingBite && Match(FishingImageSlot.Bite, native),
                false, false);
        }

        var text = newCatchDialogue.MatchedCue is null
            ? textRecognizer?.Recognize(frame, NewCatchRegion, NewCatchDetectionDimension)
            : null;
        var newCatch = newCatchDialogue.Observe(text, stage);
        var tool = Match(FishingImageSlot.Tool, native);
        var redLine = false;
        if (!newCatch)
        {
            using var reference = ReferenceImage(native);
            using var red = new Mat(reference, Crop(options.TensionRegion));
            redLine = HasRedLine(red, options);
        }
        return new(fish, bobber, false, tool, redLine,
            NewCatch: newCatch, NewCatchCue: newCatchDialogue.MatchedCue);
    }

    public bool DetectTool(CapturedFrame frame)
    {
        using var native = NativeImage(frame);
        return Match(FishingImageSlot.Tool, native);
    }

    public static bool DetectStamina(CapturedFrame frame, StaminaVisionOptions settings)
    {
        using var native = NativeImage(frame);
        var region = settings.Region.Normalize();
        var bounds = FishingImageSearch.SearchBounds(region, native.Width, native.Height);
        using var source = new Mat(native, bounds);
        using var scaled = new Mat();
        using var stamina = new Mat();
        Cv2.Resize(source, scaled, new Size(region.Width, region.Height));
        Cv2.CvtColor(scaled, stamina, ColorConversionCodes.BGRA2BGR);
        return HasStaminaWarning(stamina);
    }

    private static Rect Crop(WindowRegion region)
    {
        region = region.Normalize();
        return new(region.X, region.Y, region.Width, region.Height);
    }

    private bool Match(FishingImageSlot slot, Mat frame) =>
        searches.TryGetValue(slot, out var search) &&
        search.Find(frame, SearchRegion(slot, options)) is not null;

    public void Dispose()
    {
        foreach (var search in searches.Values)
            search.Dispose();
        searches.Clear();
        textRecognizer?.Dispose();
        textRecognizer = null;
    }

    private static bool HasStaminaWarning(Mat stamina)
    {
        const int hueMin = 8, hueMax = 28, saturationMin = 110, valueMin = 130;
        const int holeMin = 15, holeMax = 60;

        using var hsv = new Mat();
        using var mask = new Mat();
        Cv2.CvtColor(stamina, hsv, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hsv, new Scalar(hueMin, saturationMin, valueMin), new Scalar(hueMax, 255, 255), mask);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        var count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centers);
        var zeroes = 0;
        for (var component = 1; component < count; component++)
        {
            var x = stats.At<int>(component, 0);
            var y = stats.At<int>(component, 1);
            var width = stats.At<int>(component, 2);
            var height = stats.At<int>(component, 3);
            if (stats.At<int>(component, 4) is < 60 or > 800 || (double)width / height is < .35 or > .85)
                continue;
            using var blob = new Mat(height, width, MatType.CV_8UC1);
            for (var row = 0; row < height; row++)
            for (var col = 0; col < width; col++)
                blob.Set(row, col, labels.At<int>(y + row, x + col) == component ? (byte)255 : (byte)0);
            Cv2.FindContours(blob, out Point[][] contours, out HierarchyIndex[] hierarchy,
                RetrievalModes.CComp, ContourApproximationModes.ApproxSimple);
            var holes = contours.Where((_, index) => hierarchy[index].Parent >= 0).ToArray();
            if (holes.Length != 1)
                continue;
            var holePercent = Cv2.ContourArea(holes[0]) * 100 / (width * height);
            if (holePercent < holeMin || holePercent > holeMax)
                continue;
            var moments = Cv2.Moments(holes[0]);
            if (moments.M00 > 0 && Math.Abs(moments.M10 / moments.M00 / width - .5) <= .18 &&
                Math.Abs(moments.M01 / moments.M00 / height - .5) <= .18)
                zeroes++;
        }
        return zeroes == 1;
    }

    private static bool HasRedLine(Mat image, ReelVisionOptions options)
    {
        using var hsv = new Mat();
        using var high = new Mat();
        using var low = new Mat();
        Cv2.CvtColor(image, hsv, ColorConversionCodes.BGR2HSV);
        var highHueStart = Math.Clamp(options.RedLineHueHighStart,
            ReelVisionOptions.MinimumRedLineHue + 1, ReelVisionOptions.MaximumRedLineHue);
        var lowHueEnd = Math.Clamp(options.RedLineHueLowEnd,
            ReelVisionOptions.MinimumRedLineHue, highHueStart - 1);
        Cv2.InRange(hsv, new Scalar(highHueStart, 60, 100),
            new Scalar(ReelVisionOptions.MaximumRedLineHue, 255, 255), high);
        // 低段覆盖橙红鱼线（实测 H 4–12、S 115–160、V 255）。饱和度门槛 190 只能命中洋红段，
        // 放到 100 才能吃进橙红；亮度提到 195 是为了把橙色天空和水面（V 200–240）挡在外面。
        Cv2.InRange(hsv, new Scalar(ReelVisionOptions.MinimumRedLineHue, 100, 195),
            new Scalar(lowHueEnd, 255, 255), low);
        Cv2.BitwiseOr(high, low, high);
        if (Cv2.CountNonZero(high) == 0)
            return false;
        using var dilated = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.Dilate(high, dilated, kernel);
        var lines = Cv2.HoughLinesP(dilated, 1, Math.PI / 180, 40, 200, 25);
        if (lines.Length == 0)
            return false;
        // 鱼线必有斜率，先剔掉水平线与近竖直线再取最长，避免选到水面边界或窗口边框。
        var slanted = lines.Where(segment =>
        {
            var span = Math.Abs(segment.P2.X - segment.P1.X);
            if (span == 0)
                return false;
            var rise = Math.Abs(segment.P2.Y - segment.P1.Y);
            var slope = rise / (double)span;
            return slope >= ReelVisionOptions.MinimumRedLineSlope &&
                slope <= ReelVisionOptions.MaximumRedLineSlope;
        }).ToArray();
        if (slanted.Length == 0)
            return false;
        var line = slanted.MaxBy(segment => (segment.P2 - segment.P1).DotProduct(segment.P2 - segment.P1));
        var dx = line.P2.X - line.P1.X;
        var dy = line.P2.Y - line.P1.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1)
            return false;
        int CrossSection(int sample, int count, int radius)
        {
            var centerX = line.P1.X + dx * sample / (count + 1d);
            var centerY = line.P1.Y + dy * sample / (count + 1d);
            var filled = 0;
            for (var offset = -radius; offset <= radius; offset++)
            {
                var x = (int)Math.Round(centerX - dy / length * offset);
                var y = (int)Math.Round(centerY + dx / length * offset);
                if (x >= 0 && x < high.Cols && y >= 0 && y < high.Rows && high.At<byte>(y, x) != 0)
                    filled++;
            }
            return filled;
        }
        if (Enumerable.Range(1, 9).Select(sample => CrossSection(sample, 9, 10)).Order().ElementAt(4) > options.RedLineThicknessThreshold ||
            Enumerable.Range(1, 40).Count(sample => CrossSection(sample, 40, 2) > 0) < 28)
            return false;

        using var nonzero = new Mat();
        Cv2.FindNonZero(high, nonzero);
        nonzero.GetArray(out Point[] points);
        var segments = new int[Math.Clamp(options.LineSegments, 2, 30)];
        var segmentHeight = Math.Max(1, image.Height / segments.Length);
        foreach (var point in points)
            if (Math.Abs((point.X - line.P1.X) * dy - (point.Y - line.P1.Y) * dx) <= 8 * length)
                segments[Math.Min(segments.Length - 1, point.Y / segmentHeight)]++;
        return segments.Count(count => count >= options.SegmentPixels) > options.LooseSegments;
    }
}
