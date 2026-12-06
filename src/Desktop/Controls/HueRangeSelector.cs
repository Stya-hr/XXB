using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using XXB.Core.Fishing;

namespace XXB.Desktop.Controls;

public sealed class HueRangeSelector : FrameworkElement
{
    private enum Endpoint
    {
        HighStart,
        LowEnd
    }

    private static readonly Brush[] HueBrushes = CreateHueBrushes();
    private Endpoint activeEndpoint = Endpoint.HighStart;

    public static readonly DependencyProperty StartHueProperty = DependencyProperty.Register(
        nameof(StartHue), typeof(int), typeof(HueRangeSelector),
        new FrameworkPropertyMetadata(ReelVisionOptions.DefaultRedLineHueHighStart,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHueChanged));

    public static readonly DependencyProperty EndHueProperty = DependencyProperty.Register(
        nameof(EndHue), typeof(int), typeof(HueRangeSelector),
        new FrameworkPropertyMetadata(ReelVisionOptions.DefaultRedLineHueLowEnd,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHueChanged));

    public int StartHue
    {
        get => (int)GetValue(StartHueProperty);
        set => SetValue(StartHueProperty, value);
    }

    public int EndHue
    {
        get => (int)GetValue(EndHueProperty);
        set => SetValue(EndHueProperty, value);
    }

    public HueRangeSelector()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var size = Math.Min(RenderSize.Width, RenderSize.Height);
        if (size < 1)
            return;

        var center = new Point(RenderSize.Width / 2, RenderSize.Height / 2);
        var outerRadius = size * .39;
        var innerRadius = size * .27;
        var middleRadius = (outerRadius + innerRadius) / 2;
        var start = Math.Clamp(StartHue, ReelVisionOptions.MinimumRedLineHue + 1,
            ReelVisionOptions.MaximumRedLineHue);
        var end = Math.Clamp(EndHue, ReelVisionOptions.MinimumRedLineHue, start - 1);

        for (var hue = 0; hue < 180; hue++)
        {
            var first = HueAngle(hue) - .12;
            var last = HueAngle(hue + 1) + .12;
            drawing.DrawGeometry(HueBrushes[hue], null,
                CreateSector(center, innerRadius, outerRadius, first, last));
        }

        var selectedRadius = size * .47;
        var startAngle = HueAngle(start);
        var endAngle = HueAngle(end);
        if (endAngle <= startAngle)
            endAngle += 360;
        var selectedArc = CreateArc(center, selectedRadius, startAngle, endAngle);
        drawing.DrawGeometry(null, MakePen(Color.FromArgb(190, 0, 0, 0), 5), selectedArc);
        drawing.DrawGeometry(null, MakePen(Colors.White, 3), selectedArc);
        DrawEndpoint(drawing, center, middleRadius, start, size);
        DrawEndpoint(drawing, center, middleRadius, end, size);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var position = e.GetPosition(this);
        var size = Math.Min(RenderSize.Width, RenderSize.Height);
        var center = new Point(RenderSize.Width / 2, RenderSize.Height / 2);
        var radius = (position - center).Length;
        if (radius < size * .22 || radius > size * .53)
            return;

        var hue = HueAt(position, center);
        var start = Math.Clamp(StartHue, ReelVisionOptions.MinimumRedLineHue + 1,
            ReelVisionOptions.MaximumRedLineHue);
        var end = Math.Clamp(EndHue, ReelVisionOptions.MinimumRedLineHue, start - 1);
        activeEndpoint = CircularDistance(hue, start) <= CircularDistance(hue, end)
            ? Endpoint.HighStart
            : Endpoint.LowEnd;
        Focus();
        if (!CaptureMouse())
            return;

        Cursor = Cursors.SizeAll;
        MoveEndpoint(hue);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
        {
            MoveEndpoint(HueAt(e.GetPosition(this), new Point(RenderSize.Width / 2, RenderSize.Height / 2)));
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured)
            return;
        ReleaseMouseCapture();
        Cursor = Cursors.Hand;
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        Cursor = Cursors.Hand;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var change = e.Key switch
        {
            Key.Right or Key.Up => 1,
            Key.Left or Key.Down => -1,
            _ => 0
        };
        if (change == 0)
            return;

        var value = activeEndpoint == Endpoint.HighStart ? StartHue : EndHue;
        MoveEndpoint(value + change);
        e.Handled = true;
    }

    private void MoveEndpoint(int hue)
    {
        if (activeEndpoint == Endpoint.HighStart)
        {
            var minimum = Math.Clamp(EndHue, ReelVisionOptions.MinimumRedLineHue,
                ReelVisionOptions.MaximumRedLineHue - 1) + 1;
            SetCurrentValue(StartHueProperty,
                Math.Clamp(hue, minimum, ReelVisionOptions.MaximumRedLineHue));
        }
        else
        {
            var maximum = Math.Clamp(StartHue, ReelVisionOptions.MinimumRedLineHue + 1,
                ReelVisionOptions.MaximumRedLineHue) - 1;
            SetCurrentValue(EndHueProperty,
                Math.Clamp(hue, ReelVisionOptions.MinimumRedLineHue, maximum));
        }
    }

    private static void DrawEndpoint(DrawingContext drawing, Point center, double radius, int hue, double size)
    {
        var point = PointOnCircle(center, radius, HueAngle(hue));
        var handle = Math.Max(5, size * .052);
        drawing.DrawEllipse(Brushes.Black, null, point, handle + 1.5, handle + 1.5);
        drawing.DrawEllipse(Brushes.White, MakePen(Colors.Black, 1), point, handle, handle);
        drawing.DrawEllipse(HueBrushes[hue], null, point, handle * .42, handle * .42);
    }

    private static StreamGeometry CreateSector(Point center, double inner, double outer, double start, double end)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(PointOnCircle(center, outer, start), true, true);
            path.ArcTo(PointOnCircle(center, outer, end), new Size(outer, outer), 0, false,
                SweepDirection.Clockwise, true, false);
            path.LineTo(PointOnCircle(center, inner, end), true, false);
            path.ArcTo(PointOnCircle(center, inner, start), new Size(inner, inner), 0, false,
                SweepDirection.Counterclockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static StreamGeometry CreateArc(Point center, double radius, double start, double end)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(PointOnCircle(center, radius, start), false, false);
            path.ArcTo(PointOnCircle(center, radius, end), new Size(radius, radius), 0,
                end - start > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static Brush[] CreateHueBrushes()
    {
        var brushes = new Brush[180];
        for (var hue = 0; hue < brushes.Length; hue++)
        {
            var degrees = (hue + .5) * 2;
            var sector = degrees / 60;
            var secondary = 1 - Math.Abs(sector % 2 - 1);
            var (red, green, blue) = sector switch
            {
                < 1 => (1d, secondary, 0d),
                < 2 => (secondary, 1d, 0d),
                < 3 => (0d, 1d, secondary),
                < 4 => (0d, secondary, 1d),
                < 5 => (secondary, 0d, 1d),
                _ => (1d, 0d, secondary)
            };
            var brush = new SolidColorBrush(Color.FromRgb(
                (byte)Math.Round(red * 255), (byte)Math.Round(green * 255), (byte)Math.Round(blue * 255)));
            brush.Freeze();
            brushes[hue] = brush;
        }
        return brushes;
    }

    private static int HueAt(Point point, Point center)
    {
        var degrees = Math.Atan2(point.Y - center.Y, point.X - center.X) * 180 / Math.PI;
        var hue = (degrees + 90 + 360) % 360 / 2;
        return (int)Math.Floor(hue) % 180;
    }

    private static Point PointOnCircle(Point center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180;
        return new(center.X + Math.Cos(radians) * radius, center.Y + Math.Sin(radians) * radius);
    }

    private static double HueAngle(int hue) => hue * 2 - 90;

    private static int CircularDistance(int first, int second)
    {
        var distance = Math.Abs(first - second);
        return Math.Min(distance, 180 - distance);
    }

    private static Pen MakePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }

    private static void OnHueChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((HueRangeSelector)sender).InvalidateVisual();
}
