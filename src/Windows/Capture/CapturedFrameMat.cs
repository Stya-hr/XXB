using System.Runtime.InteropServices;
using OpenCvSharp;
using XXB.Core.Abstractions;

namespace XXB.Windows.Capture;

internal static class CapturedFrameMat
{
    public static Mat Create(CapturedFrame frame)
    {
        var expectedLength = checked(frame.Width * frame.Height * 4);
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Bgra.Length != expectedLength)
            throw new ArgumentException("截图像素数据长度与图像尺寸不匹配。", nameof(frame));

        if (MemoryMarshal.TryGetArray(frame.Bgra, out var segment) &&
            segment.Array is { } pixels && segment.Offset == 0 && segment.Count == expectedLength)
            return Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, pixels);

        return Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Bgra.ToArray());
    }
}
