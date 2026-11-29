using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace XXB.Desktop.Controls;

public class WorkbenchWindow : Window
{
    public const double TitleHeight = 50;
    public const double ShadowInset = 20;

    public static readonly DependencyProperty CaptionHeightProperty = DependencyProperty.Register(
        nameof(CaptionHeight), typeof(double), typeof(WorkbenchWindow),
        new FrameworkPropertyMetadata(TitleHeight, FrameworkPropertyMetadataOptions.AffectsMeasure, OnCaptionHeightChanged));

    public static readonly DependencyProperty CaptionTitleFontSizeProperty = DependencyProperty.Register(
        nameof(CaptionTitleFontSize), typeof(double), typeof(WorkbenchWindow),
        new FrameworkPropertyMetadata(18d));

    public static readonly DependencyProperty ShowMaximizeButtonProperty = DependencyProperty.Register(
        nameof(ShowMaximizeButton), typeof(bool), typeof(WorkbenchWindow),
        new FrameworkPropertyMetadata(true));

    public static readonly DependencyProperty CaptionActionsProperty = DependencyProperty.Register(
        nameof(CaptionActions), typeof(object), typeof(WorkbenchWindow));

    public double CaptionHeight
    {
        get => (double)GetValue(CaptionHeightProperty);
        set => SetValue(CaptionHeightProperty, value);
    }

    public double CaptionTitleFontSize
    {
        get => (double)GetValue(CaptionTitleFontSizeProperty);
        set => SetValue(CaptionTitleFontSizeProperty, value);
    }

    public bool ShowMaximizeButton
    {
        get => (bool)GetValue(ShowMaximizeButtonProperty);
        set => SetValue(ShowMaximizeButtonProperty, value);
    }

    public object? CaptionActions
    {
        get => GetValue(CaptionActionsProperty);
        set => SetValue(CaptionActionsProperty, value);
    }

    private readonly WindowChrome chrome = new()
    {
        GlassFrameThickness = new Thickness(0),
        CornerRadius = new CornerRadius(0),
        UseAeroCaptionButtons = false
    };

    public WorkbenchWindow()
    {
        WindowChrome.SetWindowChrome(this, chrome);
        UpdateChrome();
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => SystemCommands.MaximizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, _) => SystemCommands.RestoreWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(this)));
    }

    private static void OnCaptionHeightChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is WorkbenchWindow window)
            window.UpdateChrome();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook(ApplyWindowSizeLimits);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        const double resizeWidth = 5;
        bool maximized = WindowState == WindowState.Maximized;
        chrome.ResizeBorderThickness = new Thickness(maximized ? 0 : ShadowInset + resizeWidth);
        chrome.CaptionHeight = maximized ? CaptionHeight : Math.Max(0, CaptionHeight - resizeWidth);
    }

    private nint ApplyWindowSizeLimits(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0024)
            return 0;

        var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var dpi = VisualTreeHelper.GetDpi(this);
        limits.MinTrackSize.X = Math.Max(limits.MinTrackSize.X, (int)Math.Ceiling(MinWidth * dpi.DpiScaleX));
        limits.MinTrackSize.Y = Math.Max(limits.MinTrackSize.Y, (int)Math.Ceiling(MinHeight * dpi.DpiScaleY));

        // Keep the borderless window inside the current monitor's work area.
        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor))
        {
            limits.MaxPosition.X = monitor.Work.Left - monitor.Bounds.Left;
            limits.MaxPosition.Y = monitor.Work.Top - monitor.Bounds.Top;
            limits.MaxSize.X = monitor.Work.Right - monitor.Work.Left;
            limits.MaxSize.Y = monitor.Work.Bottom - monitor.Work.Top;
        }

        Marshal.StructureToPtr(limits, lParam, false);
        handled = true;
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public PixelRect Bounds, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public PixelPoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
