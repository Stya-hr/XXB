using System.Runtime.InteropServices;
using OpenCvSharp;
using XXB.Core.Abstractions;
using XXB.Windows.Capture;

internal static partial class Program
{
    private static void TestCapturedFrameMat()
    {
        var pixels = new byte[] { 1, 2, 3, 4 };
        using (var mat = CapturedFrameMat.Create(new CapturedFrame(1, 1, 1, pixels)))
        {
            pixels[0] = 9;
            var result = new byte[4];
            Marshal.Copy(mat.Data, result, 0, result.Length);
            Check(result[0] == 9, "OpenCV Mat reads the original full-frame array without copying");
        }

        var padded = new byte[] { 99, 1, 2, 3, 4, 88 };
        using (var mat = CapturedFrameMat.Create(
                   new CapturedFrame(1, 1, 1, new ReadOnlyMemory<byte>(padded, 1, 4))))
        {
            padded[1] = 9;
            var result = new byte[4];
            Marshal.Copy(mat.Data, result, 0, result.Length);
            Check(result.SequenceEqual(new byte[] { 1, 2, 3, 4 }),
                "OpenCV Mat copies offset frame memory into a correctly aligned image");
        }

        Console.WriteLine("PASS captured frame OpenCV memory");
    }
}
