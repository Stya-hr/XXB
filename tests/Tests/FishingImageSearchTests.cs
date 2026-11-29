using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;
using XXB.Desktop.Session;
using XXB.Windows.Inference;
using XXB.Windows.Input;
using XXB.Windows.Ocr;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

internal static partial class Program
{
    private static void TestFishingImageSearch()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "image-search-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var builtIn = Path.Combine(AppContext.BaseDirectory, "assets", "templates");
        const string assetId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        Directory.CreateDirectory(Path.Combine(data, "fishing-images"));

        try
        {
            using var template = CreateTemplate(32, 16);
            Check(Cv2.ImEncode(".png", template, out var encoded), "encode a synthetic template");
            File.WriteAllBytes(Path.Combine(data, "fishing-images", assetId + ".png"), encoded);

            var defaultOptions = new ReelVisionOptions().ImageSearch(FishingImageSlot.Bite);
            Check(defaultOptions.Similarity == 80, "template search keeps its default similarity threshold");
            var persisted = JsonSerializer.Deserialize<ImageSearchOptions>(
                $$"""{"Similarity":76,"Asset":"{{assetId}}"}""")!;
            Check(persisted.Similarity == 76 && persisted.Asset == assetId,
                "existing template settings retain similarity and template asset");

            var templatesWithoutNewCatch = Path.Combine(root, "templates-without-new-catch");
            Directory.CreateDirectory(templatesWithoutNewCatch);
            foreach (var file in new[] { "bite_icon.png", "fishing_tool.png" })
                File.Copy(Path.Combine(builtIn, file), Path.Combine(templatesWithoutNewCatch, file));
            var templatesOptionalForNewCatch = false;
            try
            {
                using var visionWithoutThird = new FishingVision(templatesWithoutNewCatch,
                    ocrDirectory: Path.Combine(AppContext.BaseDirectory, "assets", "ocr"));
                templatesOptionalForNewCatch = true;
            }
            catch (FileNotFoundException error) when (error.FileName?.Contains("new_fish_", StringComparison.Ordinal) == true)
            {
            }
            Check(templatesOptionalForNewCatch, "new-catch recognition no longer requires image templates");

            var region = new WindowRegion(270, 190, 300, 220);
            var bounds = FishingImageSearch.SearchBounds(region, 1600, 1000);
            Check(bounds.X == 225 && bounds.Y == 175 && bounds.Width == 250 && bounds.Height == 205,
                "search region maps to the native 16:10 frame");

            using var search = new FishingImageSearch(encoded, new(Similarity: 99), useAlpha: false);
            TestTransparentTemplateMask();
            TestOversizedTemplateRejection();
            var runtimeOptions = new ReelVisionOptions(BiteThreshold: 99)
            {
                BiteRegion = region,
                ImageSearches = new()
                {
                    [FishingImageSlot.Bite] = new(Similarity: 80, Asset: assetId)
                }
            };
            using var vision = new FishingVision(builtIn, runtimeOptions, dataDirectory: data,
                ocrDirectory: Path.Combine(AppContext.BaseDirectory, "assets", "ocr"));

            foreach (var scale in new[] { .75, 1.35, 1.5 })
            {
                var capture = CreateCapture(template, 1600, 1000, 240, 200, scale, scale, (long)(scale * 100));
                using var frame = FishingVision.NativeImage(capture);
                var hit = search.Find(frame, region);
                var expectedWidth = (int)Math.Round(template.Width * scale);
                var expectedHeight = (int)Math.Round(template.Height * scale);
                Check(hit is { X: 240, Y: 200, Score: >= .99 } &&
                    hit.Value.Width == expectedWidth && hit.Value.Height == expectedHeight &&
                    Math.Abs(hit.Value.Width / (double)hit.Value.Height - template.Width / (double)template.Height) < .06,
                    $"template matches at {scale:P0} while preserving its aspect ratio ({hit})");
                Check(vision.Observe(capture, FishingStage.Bite, null, null).Bite,
                    "runtime fishing detection uses scaled template matching on the native frame");
                Check(search.Find(frame, new(0, 0, 100, 100)) is null,
                    "template matches remain constrained to the configured search region");
            }

            var stretched = CreateCapture(template, 1600, 1000, 240, 200, 1.5, 1.0, 3);
            using (var frame = FishingVision.NativeImage(stretched))
            {
                var timer = Stopwatch.StartNew();
                var miss = search.Find(frame, WindowRegion.Full);
                Console.WriteLine($"Full-window negative template scale search: {timer.Elapsed.TotalMilliseconds:F1} ms");
                Check(miss is null, "independent horizontal stretching does not count as proportional scaling");
            }

            Console.WriteLine("PASS template settings, native-frame scaling, aspect ratio, ROI and runtime search");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static void TestFishingNewCatchOcr(string assets)
    {
        var firstDialog = CreateTextCapture("到达", 1);
        var secondDialog = CreateTextCapture("鲑鱼获得奖励", 2);
        using var recognizer = new PaddleTextRecognizer(Path.Combine(assets, "ocr"));
        var firstText = recognizer.Recognize(firstDialog, new(422, 734, 1075, 335), 960);
        var secondText = recognizer.Recognize(secondDialog, new(422, 734, 1075, 335), 960);
        Console.WriteLine($"First dialogue OCR: '{firstText}'");
        Console.WriteLine($"Second dialogue OCR: '{secondText}'");

        var tracker = new NewCatchDialogueTracker();
        Check(tracker.Observe(firstText, FishingStage.Reel),
            "the first-dialog OCR cue immediately arms region clicking");
        Check(tracker.MatchedCue == "到",
            "the OCR first-dialog detector accepts and records one matching character");
        Check(tracker.Observe(null, FishingStage.Reel),
            "the OCR cue remains latched through a blank frame");
        Check(!string.IsNullOrWhiteSpace(secondText) && tracker.Observe(secondText, FishingStage.Reel),
            "the OCR cue remains active when the next dialog text is arbitrary");

        var cycle = new FishingCycle(new() { AutoFind = false });
        cycle.Tick(new(default, default, true, false, false), TimeSpan.Zero);
        Check(cycle.Stage == FishingStage.Reel, "the OCR confirmation test starts in the reel stage");
        var firstClick = cycle.Tick(new(default, default, false, false, false,
            NewCatch: tracker.Observe(firstText, FishingStage.Reel), NewCatchCue: tracker.MatchedCue),
            TimeSpan.FromMilliseconds(100));
        var repeatedClick = cycle.Tick(new(default, default, false, false, false,
            NewCatch: tracker.Observe(null, FishingStage.Reel), NewCatchCue: tracker.MatchedCue),
            TimeSpan.FromMilliseconds(270));
        Check(firstClick.Select(action => action.Kind)
                .SequenceEqual([ActionKind.ReleaseLeft, ActionKind.ClickNewCatchRegion]) &&
            repeatedClick.Select(action => action.Kind)
                .SequenceEqual([ActionKind.ReleaseLeft, ActionKind.ClickNewCatchRegion]) &&
            cycle.Stage == FishingStage.Reel,
            "the first OCR hit starts region clicking and a blank OCR frame does not stop it");
        var confirmed = cycle.Tick(new(default, default, false, true, false,
            NewCatch: tracker.Observe(secondText, FishingStage.Reel), NewCatchCue: tracker.MatchedCue),
            TimeSpan.FromMilliseconds(440));
        Check(confirmed.Single().Kind == ActionKind.ReleaseLeft &&
            cycle.LastTransition is { Reason: FishingTransitionReason.NewCatch, Evidence: "到" },
            "the tool indicator stops region clicking and confirms the catch");

        var clickPoint = FishingInput.RegionCenterClientPoint(FishingVision.NewCatchRegion, 960, 540);
        Check(clickPoint == (479, 450),
            "background click coordinates map the OCR region center into the captured frame");
        Check(Enumerable.Range(0, 1000)
                .Select(_ => WorkingSession.NextNewCatchClickIntervalMilliseconds())
                .All(milliseconds => milliseconds is >= 200 and <= 600),
            "new-catch click delays stay within the inclusive 200–600 ms range");

        Console.WriteLine("PASS fishing new-catch OCR latch, repeated region clicks and Tool confirmation");
    }

    private static CapturedFrame CreateTextCapture(string text, long sequence)
    {
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(Brushes.Black, null, new WpfRect(0, 0, 1920, 1080));
            context.DrawRectangle(Brushes.White, null, new WpfRect(422, 734, 1075, 335));
            var label = new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), System.Windows.FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 32, Brushes.Black, 1);
            context.DrawText(label, new WpfPoint(450, 760));
        }

        var bitmap = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var pixels = new byte[1920 * 1080 * 4];
        bitmap.CopyPixels(pixels, 1920 * 4, 0);
        return new(sequence, 1920, 1080, pixels);
    }

    private static void TestTransparentTemplateMask()
    {
        const int backgroundBlue = 17;
        const int backgroundGreen = 31;
        const int backgroundRed = 49;
        using var template = new Mat(32, 48, MatType.CV_8UC4,
            new Scalar(backgroundBlue, backgroundGreen, backgroundRed, 0));
        for (var y = 8; y < 24; y++)
        for (var x = 12; x < 36; x++)
            template.Set(y, x, new Vec4b(
                (byte)((x * 37 + y * 13 + 19) % 256),
                (byte)((x * 11 + y * 53 + 71) % 256),
                (byte)((x * 29 + y * 31 + 137) % 256), 255));
        Check(Cv2.ImEncode(".png", template, out var encoded), "encode a sparse-alpha template");

        using var search = new FishingImageSearch(encoded, new(Similarity: 99));
        using var frame = new Mat(240, 320, MatType.CV_8UC3,
            new Scalar(backgroundBlue, backgroundGreen, backgroundRed));
        using (var target = new Mat(frame, new OpenCvSharp.Rect(180, 120, template.Width, template.Height)))
        using (var bgr = new Mat())
        {
            Cv2.CvtColor(template, bgr, ColorConversionCodes.BGRA2BGR);
            bgr.CopyTo(target);
        }

        var hit = search.Find(frame, WindowRegion.Full);
        Check(hit is { X: 180, Y: 120, Score: >= .99, Scale: 1 },
            $"coarse search retains a sparse transparent mask ({hit})");
    }

    private static void TestOversizedTemplateRejection()
    {
        using var tooWide = new Mat(1, 8193, MatType.CV_8UC1, Scalar.All(0));
        Check(Cv2.ImEncode(".png", tooWide, out var tooWideEncoded), "encode an over-dimension template");
        Check(RejectsTemplate(tooWideEncoded), "template edge length is bounded before scale generation");

        using var tooManyPixels = new Mat(4096, 4097, MatType.CV_8UC1, Scalar.All(0));
        Check(Cv2.ImEncode(".png", tooManyPixels, out var tooManyPixelsEncoded),
            "encode an over-pixel-count template");
        Check(RejectsTemplate(tooManyPixelsEncoded), "template pixel count is bounded before scale generation");

        using var tooManyVariants = new Mat(800, 800, MatType.CV_8UC1, Scalar.All(0));
        Check(Cv2.ImEncode(".png", tooManyVariants, out var tooManyVariantsEncoded),
            "encode a template with a valid source size but excessive scale variants");
        Check(RejectsTemplate(tooManyVariantsEncoded), "scale variant memory is bounded for valid source templates");

        static bool RejectsTemplate(byte[] encoded)
        {
            try
            {
                using var _ = new FishingImageSearch(encoded, new());
                return false;
            }
            catch (InvalidDataException)
            {
                return true;
            }
        }
    }

    private static Mat CreateTemplate(int width, int height)
    {
        var template = new Mat(height, width, MatType.CV_8UC3);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            template.Set(y, x, new Vec3b(
                (byte)((x * 37 + y * 13 + 19) % 256),
                (byte)((x * 11 + y * 53 + 71) % 256),
                (byte)((x * 29 + y * 31 + 137) % 256)));
        return template;
    }

    private static CapturedFrame CreateCapture(Mat template, int width, int height, int x, int y,
        double scaleX, double scaleY, long sequence)
    {
        var scaledWidth = (int)Math.Round(template.Width * scaleX);
        var scaledHeight = (int)Math.Round(template.Height * scaleY);
        using var frame = new Mat(height, width, MatType.CV_8UC4, new Scalar(17, 31, 49, 255));
        using var bgra = new Mat();
        using var scaled = new Mat();
        using var target = new Mat(frame, new OpenCvSharp.Rect(x, y, scaledWidth, scaledHeight));
        Cv2.CvtColor(template, bgra, ColorConversionCodes.BGR2BGRA);
        Cv2.Resize(bgra, scaled, new OpenCvSharp.Size(scaledWidth, scaledHeight), 0, 0,
            scaleX < 1 || scaleY < 1 ? InterpolationFlags.Area : InterpolationFlags.Cubic);
        scaled.CopyTo(target);
        var pixels = new byte[width * height * 4];
        Marshal.Copy(frame.Data, pixels, 0, pixels.Length);
        return new(sequence, width, height, pixels);
    }
}
