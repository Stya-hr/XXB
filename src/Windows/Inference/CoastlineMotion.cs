using OpenCvSharp;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;
using XXB.Windows.Capture;

namespace XXB.Windows.Inference;

public sealed class CoastlineMotion : IDisposable
{
    private Mat? previousGray;
    private Point2f[] previousPoints = [];
    private TimeSpan previousTime;
    private double elapsed;
    private double displacement;

    public CoastlineMotionState Observe(CapturedFrame frame, byte[] masks, int width, int height, int feetX, int feetY,
        TimeSpan now, CoastlineDecision previousAction, CoastlineObservation observation = default)
    {
        if (!CaptureCoordinateMapper.TryGetClientArea(frame, out var clientArea))
            return CoastlineMotionState.Unknown;

        using var bgra = CapturedFrameMat.Create(frame);
        using var client = new Mat(bgra, new Rect(clientArea.X, clientArea.Y, clientArea.Width, clientArea.Height));
        using var small = new Mat();
        Cv2.Resize(client, small, new Size(width, height), interpolation: InterpolationFlags.Area);
        using var gray = new Mat();
        Cv2.CvtColor(small, gray, ColorConversionCodes.BGRA2GRAY);

        var state = CoastlineMotionState.Unknown;
        var interval = (now - previousTime).TotalSeconds;
        if (previousGray is { } before && previousPoints.Length >= 12 && interval is > .02 and < .8 &&
            previousAction is { Keys: not MovementKeys.None, Turn: 0 })
        {
            Point2f[] next = [];
            Cv2.CalcOpticalFlowPyrLK(before, gray, previousPoints, ref next, out var status, out _);
            var distances = new List<double>();
            for (var i = 0; i < status.Length; i++)
                if (status[i] != 0)
                {
                    var dx = next[i].X - previousPoints[i].X;
                    var dy = next[i].Y - previousPoints[i].Y;
                    distances.Add(Math.Sqrt(dx * dx + dy * dy));
                }
            if (distances.Count >= 10)
            {
                distances.Sort();
                var mid = distances.Count / 2;
                displacement += (distances[mid] + distances[(distances.Count - 1) / 2]) / 2;
                elapsed += Math.Min(interval, previousAction.HoldMilliseconds / 1000d);
                state = displacement >= 4 ? CoastlineMotionState.Moving :
                    elapsed >= 2.5 ? CoastlineMotionState.Stuck : CoastlineMotionState.Unknown;
                if (state != CoastlineMotionState.Unknown)
                    elapsed = displacement = 0;
            }
        }
        else
        {
            elapsed = displacement = 0;
        }

        var ground = new byte[masks.Length];
        for (var y = (int)(height * .18); y < height * .85; y++)
        for (var x = (int)(width * .08); x < width * .92; x++)
        {
            if (Math.Abs(x - feetX) < width * .065 && y > feetY - height * .24 && y < feetY + height * .06)
                continue;
            var value = masks[y * width + x];
            if (observation.SeaOnlyFallback)
            {
                if (observation.SeaEdge is not { } edge ||
                    Math.Abs(x - edge.X) > width * .15 ||
                    y < edge.Y + edge.Slope * (x - edge.X) + height * .04 || (value & 5) != 0)
                    continue;
                ground[y * width + x] = 255;
            }
            else if ((value & 6) == 2)
            {
                ground[y * width + x] = 255;
            }
        }
        using var groundMask = Mat.FromPixelData(height, width, MatType.CV_8UC1, ground);
        previousPoints = Cv2.GoodFeaturesToTrack(gray, 80, .02, 7, groundMask, 3, false, .04);
        previousGray?.Dispose();
        previousGray = gray.Clone();
        previousTime = now;
        return state;
    }

    public void Reset()
    {
        previousGray?.Dispose();
        previousGray = null;
        previousPoints = [];
        elapsed = displacement = 0;
    }

    public void Dispose() => Reset();
}
