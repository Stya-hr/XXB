using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;
using XXB.Desktop.Controls;
using XXB.Desktop.Session;
using XXB.Windows.Inference;

namespace XXB.Desktop.Views;

/// <summary>
/// 游戏内叠加：无边框、点击穿透、跟随目标窗口客户区。
/// 只画寻路掩码、脚点、方向和当前决策，不抢焦点、不参与输入。
/// </summary>
internal sealed class OverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMilliseconds(800);

    private readonly IWorkbenchSession session;
    private readonly DispatcherTimer refresh;
    private readonly OverlayLayer layer = new();
    private readonly TextBlock status = new()
    {
        FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
        FontSize = 14,
        LineHeight = 21,
        Foreground = Brushes.White,
        TextWrapping = TextWrapping.NoWrap
    };

    internal OverlayWindow(IWorkbenchSession session)
    {
        this.session = session;
        Title = "XXB 叠加";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var hud = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(150, 10, 12, 16)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(18),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = status,
            IsHitTestVisible = false
        };
        var root = new Grid();
        root.Children.Add(layer);
        root.Children.Add(hud);
        Content = root;

        SourceInitialized += (_, _) => MakeClickThrough();
        refresh = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        refresh.Tick += (_, _) => Refresh();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        Refresh();
        refresh.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        refresh.Stop();
        base.OnClosed(e);
    }

    /// <summary>状态条文本：当前阶段、按键、朝向和掩码类型。</summary>
    internal static string Describe(FishingPreviewFrame? preview)
    {
        if (preview is null)
            return "等待钓鱼数据";

        var decision = preview.Decision;
        var phase = decision?.Phase ?? "待机";
        var flag = decision switch
        {
            { SeaPush: true } => "贴近",
            { FromMemory: true } => "记忆",
            { DockDetour: true } => "绕码头",
            _ => "巡线"
        };
        var heading = preview.CoastHeading is { } value ? value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "—";
        var mask = preview.Patrol?.Mask is { } painted
            ? painted.Coastline ? "海/滩/码头" : "白线"
            : "—";
        return $"{phase}  [{flag}]\n按键 {DescribeKeys(decision?.Keys ?? MovementKeys.None)}   " +
            $"朝向 {heading}   掩码 {mask}";
    }

    internal static string DescribeKeys(MovementKeys keys)
    {
        if (keys == MovementKeys.None)
            return "—";
        var parts = new List<string>(4);
        if ((keys & MovementKeys.Forward) != 0)
            parts.Add("W");
        if ((keys & MovementKeys.Left) != 0)
            parts.Add("A");
        if ((keys & MovementKeys.Back) != 0)
            parts.Add("S");
        if ((keys & MovementKeys.Right) != 0)
            parts.Add("D");
        return string.Join("+", parts);
    }

    private void Refresh()
    {
        var preview = session.FishingPreview;
        if (preview is null || Environment.TickCount64 - preview.Timestamp > StaleAfter.TotalMilliseconds)
        {
            if (Visibility == Visibility.Visible)
                Visibility = Visibility.Hidden;
            return;
        }

        var handle = preview.Frame.Window;
        if (handle == 0 || !GetClientRect(handle, out var client) ||
            client.Right <= client.Left || client.Bottom <= client.Top)
        {
            if (Visibility == Visibility.Visible)
                Visibility = Visibility.Hidden;
            return;
        }

        // 只有目标窗口在前台时才显示，避免叠加层盖在桌面/其它窗口上。
        if (GetForegroundWindow() != handle)
        {
            if (Visibility == Visibility.Visible)
                Visibility = Visibility.Hidden;
            return;
        }

        var origin = default(NativePoint);
        if (!ClientToScreen(handle, ref origin))
        {
            if (Visibility == Visibility.Visible)
                Visibility = Visibility.Hidden;
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        Left = origin.X / dpi.DpiScaleX;
        Top = origin.Y / dpi.DpiScaleY;
        Width = (client.Right - client.Left) / dpi.DpiScaleX;
        Height = (client.Bottom - client.Top) / dpi.DpiScaleY;
        if (Visibility != Visibility.Visible)
            Visibility = Visibility.Visible;

        layer.Update(preview, session.FishingOptions);
        status.Text = Describe(preview);
    }

    private void MakeClickThrough()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLong(handle, GwlExStyle);
        SetWindowLong(handle, GwlExStyle, style | WsExTransparent | WsExNoActivate | WsExToolWindow);
    }

    /// <summary>只画叠加层，不画游戏画面本身。</summary>
    private sealed class OverlayLayer : FrameworkElement
    {
        private static readonly Pen FeetPen = MakePen(Color.FromRgb(255, 90, 90), 2);
        private static readonly Pen DirectionPen = MakePen(Color.FromRgb(255, 214, 0), 3);
        private static readonly Pen RingPen = MakePen(Color.FromRgb(120, 200, 255), 1.5);
        private FishingPreviewFrame? preview;
        private FishingOptions options = new();
        private PatrolMask? maskSource;
        private BitmapSource? maskBitmap;

        internal void Update(FishingPreviewFrame? next, FishingOptions fishing)
        {
            preview = next;
            options = fishing;
            var mask = next?.Patrol?.Mask;
            if (!ReferenceEquals(mask, maskSource))
            {
                maskSource = mask;
                maskBitmap = mask is null ? null : PreviewCanvas.CreateMask(mask);
            }

            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (preview is null || RenderSize.Width <= 0 || RenderSize.Height <= 0)
                return;

            dc.PushTransform(new ScaleTransform(RenderSize.Width / WindowRegion.ReferenceWidth,
                RenderSize.Height / WindowRegion.ReferenceHeight));
            if (maskBitmap is { } bitmap && maskSource is { } mask)
                dc.DrawImage(bitmap, new Rect(mask.Left, mask.Top, mask.Width * mask.Scale,
                    bitmap.PixelHeight * mask.Scale));

            var feet = new Point(options.WhiteLine.FeetX, options.WhiteLine.FeetY);
            dc.DrawLine(FeetPen, new Point(feet.X - 14, feet.Y), new Point(feet.X + 14, feet.Y));
            dc.DrawLine(FeetPen, new Point(feet.X, feet.Y - 14), new Point(feet.X, feet.Y + 14));

            if (preview.Direction is { } direction)
            {
                var angle = direction.Angle * Math.PI / 180;
                var radius = Math.Max(1, preview.Radius);
                dc.DrawEllipse(null, RingPen, feet, radius, radius);
                dc.DrawLine(DirectionPen, feet,
                    new Point(feet.X + Math.Cos(angle) * radius, feet.Y + Math.Sin(angle) * radius));
            }

            if (preview.CoastHeading is { } heading)
                dc.DrawLine(DirectionPen, feet,
                    new Point(Math.Clamp(heading, 0, 1) * WindowRegion.ReferenceWidth, feet.Y - 155));

            dc.Pop();
        }

        private static Pen MakePen(Color color, double thickness)
        {
            var pen = new Pen(new SolidColorBrush(color), thickness);
            pen.Freeze();
            return pen;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint handle, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint handle, ref NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint handle, int index, int value);
}
