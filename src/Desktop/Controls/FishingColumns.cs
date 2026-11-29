using System.Windows;
using System.Windows.Controls;

namespace XXB.Desktop.Controls;

public sealed class FishingColumns : Control
{
    public static readonly DependencyProperty LeftProperty = DependencyProperty.Register(
        nameof(Left), typeof(UIElement), typeof(FishingColumns));

    public static readonly DependencyProperty RightProperty = DependencyProperty.Register(
        nameof(Right), typeof(UIElement), typeof(FishingColumns));

    public static readonly DependencyProperty LeftWidthProperty = DependencyProperty.Register(
        nameof(LeftWidth), typeof(GridLength), typeof(FishingColumns), new PropertyMetadata(new GridLength(1, GridUnitType.Star)));

    private static readonly DependencyPropertyKey IsCompactPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsCompact), typeof(bool), typeof(FishingColumns), new PropertyMetadata(false));

    public static readonly DependencyProperty IsCompactProperty = IsCompactPropertyKey.DependencyProperty;

    public UIElement? Left { get => (UIElement?)GetValue(LeftProperty); set => SetValue(LeftProperty, value); }
    public UIElement? Right { get => (UIElement?)GetValue(RightProperty); set => SetValue(RightProperty, value); }
    public GridLength LeftWidth { get => (GridLength)GetValue(LeftWidthProperty); set => SetValue(LeftWidthProperty, value); }
    public bool IsCompact => (bool)GetValue(IsCompactProperty);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (sizeInfo.WidthChanged)
            SetValue(IsCompactPropertyKey, sizeInfo.NewSize.Width < 600);
    }
}
