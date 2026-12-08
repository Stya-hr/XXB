using System.Runtime.InteropServices;
using XXB.Core.Abstractions;

namespace XXB.Windows.Capture;

public static class WindowGeometry
{
    /// <summary>
    /// Reads the distance from the window's outer top edge to its client area's top edge.
    /// This includes the title bar and top border on standard framed windows.
    /// </summary>
    public static bool TryGetTopNonClientHeight(CapturedFrame frame, out int height)
    {
        height = 0;
        if (frame.Window == 0 || frame.ProcessId == 0 ||
            GetWindowThreadProcessId(frame.Window, out var processId) == 0 ||
            processId != frame.ProcessId ||
            !GetWindowRect(frame.Window, out var windowRect))
            return false;

        var clientOrigin = new Point();
        if (!ClientToScreen(frame.Window, ref clientOrigin))
            return false;

        var measuredHeight = clientOrigin.Y - windowRect.Top;
        if (measuredHeight < 0 || measuredHeight > 8192)
            return false;

        height = measuredHeight;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref Point point);
}
