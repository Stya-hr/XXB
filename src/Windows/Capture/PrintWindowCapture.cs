using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using XXB.Core.Abstractions;

namespace XXB.Windows.Capture;

public sealed class PrintWindowCapture : IWindowCapture, IDisposable
{
    public static WindowIdentity DefaultTarget { get; } = new("", "PetitPlanet.exe", "");
    private long sequence;
    private nint cachedHandle;
    private WindowIdentity? cachedTarget;
    private readonly object surfaceGate = new();
    private nint surface;
    private nint surfaceBitmap;
    private nint surfaceBits;
    private nint surfacePrevious;
    private int surfaceWidth;
    private int surfaceHeight;
    private bool disposed;

    public IReadOnlyList<WindowIdentity> ListWindows()
    {
        var windows = new List<WindowIdentity>();
        EnumWindows((window, _) =>
        {
            if (Identify(window) is { Title.Length: > 0 } identity)
                windows.Add(identity);
            return true;
        }, 0);
        return windows.Distinct().OrderBy(window => window.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static bool MatchesClient(CapturedFrame frame) =>
        IsWindowVisible(frame.Window) && !IsIconic(frame.Window) &&
        GetWindowThreadProcessId(frame.Window, out var processId) != 0 && processId == frame.ProcessId &&
        GetClientRect(frame.Window, out var rect) && rect.Right == frame.Width && rect.Bottom == frame.Height;

    public CaptureResult Capture(WindowIdentity target)
    {
        var window = Resolve(target);
        if (window == 0)
            return new(null, "等待目标窗口");
        if (IsIconic(window))
            return new(null, "目标窗口已最小化");
        if (!GetClientRect(window, out var rect) || rect.Right is <= 0 or > 8192 || rect.Bottom is <= 0 or > 8192)
            return new(null, "目标窗口尺寸无效");

        lock (surfaceGate)
        {
            if (disposed)
                return new(null, "截图器已释放");
            if (!EnsureSurface(rect.Right, rect.Bottom))
                return new(null, "无法分配截图缓冲区");
            if (!PrintWindow(window, surface, 3))
                return new(null, "PrintWindow 截图失败");

            var pixels = GC.AllocateUninitializedArray<byte>(rect.Right * rect.Bottom * 4);
            Marshal.Copy(surfaceBits, pixels, 0, pixels.Length);
            GetWindowThreadProcessId(window, out var processId);
            return new(new CapturedFrame(++sequence, rect.Right, rect.Bottom, pixels, window, processId), null);
        }
    }

    private bool EnsureSurface(int width, int height)
    {
        if (surface != 0 && surfaceWidth == width && surfaceHeight == height)
            return true;

        ReleaseSurface();

        var dc = CreateCompatibleDC(0);
        if (dc == 0)
            return false;

        var header = new BitmapHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapHeader>(),
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32
        };
        var bitmap = CreateDIBSection(dc, in header, 0, out var bits, 0, 0);
        if (bitmap == 0 || bits == 0)
        {
            if (bitmap != 0)
                DeleteObject(bitmap);
            DeleteDC(dc);
            return false;
        }

        var previous = SelectObject(dc, bitmap);
        if (previous == 0 || previous == -1)
        {
            DeleteObject(bitmap);
            DeleteDC(dc);
            return false;
        }

        surface = dc;
        surfaceBitmap = bitmap;
        surfaceBits = bits;
        surfacePrevious = previous;
        surfaceWidth = width;
        surfaceHeight = height;
        return true;
    }

    private void ReleaseSurface()
    {
        if (surface != 0)
        {
            if (surfacePrevious != 0 && surfacePrevious != -1)
                SelectObject(surface, surfacePrevious);
            if (surfaceBitmap != 0)
                DeleteObject(surfaceBitmap);
            DeleteDC(surface);
        }

        surface = 0;
        surfaceBitmap = 0;
        surfaceBits = 0;
        surfacePrevious = 0;
        surfaceWidth = 0;
        surfaceHeight = 0;
    }

    public void Dispose()
    {
        lock (surfaceGate)
        {
            if (disposed)
                return;
            disposed = true;
            ReleaseSurface();
        }
    }

    private nint Resolve(WindowIdentity target)
    {
        if (cachedTarget == target && Identify(cachedHandle) is { } current && Matches(target, current))
            return cachedHandle;

        cachedTarget = target;
        cachedHandle = 0;
        EnumWindows((window, _) =>
        {
            if (Identify(window) is not { } candidate || !Matches(target, candidate))
                return true;
            cachedHandle = window;
            return false;
        }, 0);
        return cachedHandle;
    }

    private static bool Matches(WindowIdentity requested, WindowIdentity actual) =>
        (requested.Process.Length == 0 || string.Equals(requested.Process, actual.Process, StringComparison.OrdinalIgnoreCase)) &&
        (requested.Title.Length == 0 || requested.Title == actual.Title) &&
        (requested.ClassName.Length == 0 || requested.ClassName == actual.ClassName);

    private static WindowIdentity? Identify(nint window)
    {
        if (window == 0 || !IsWindowVisible(window))
            return null;
        GetWindowThreadProcessId(window, out var processId);
        if (processId == 0 || processId == Environment.ProcessId)
            return null;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            var title = new StringBuilder(1024);
            var windowClass = new StringBuilder(256);
            GetWindowText(window, title, title.Capacity);
            GetClassName(window, windowClass, windowClass.Capacity);
            return new WindowIdentity(title.ToString(), process.ProcessName + ".exe", windowClass.ToString());
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private delegate bool WindowCallback(nint window, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPixelsPerMeter, YPixelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, in BitmapHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
