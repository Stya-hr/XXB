using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace XXB.Desktop.Controls;

public sealed class RoundedClipBorder : Border
{
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == CornerRadiusProperty)
            UpdateClip();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateClip();
    }

    private void UpdateClip()
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            Clip = null;
            return;
        }

        double radius = CornerRadius.TopLeft;
        Clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
    }
}
