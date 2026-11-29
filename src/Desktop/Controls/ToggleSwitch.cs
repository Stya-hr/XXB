using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace XXB.Desktop.Controls;

[TemplatePart(Name = "PART_Knob", Type = typeof(FrameworkElement))]
public sealed class ToggleSwitch : CheckBox
{
    private static readonly TimeSpan MotionDuration = TimeSpan.FromMilliseconds(190);
    private TranslateTransform? position;
    private ScaleTransform? stretch;
    private bool isToggleInteraction;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        position = null;
        stretch = null;
        if (GetTemplateChild("PART_Knob") is not FrameworkElement knob)
            return;

        position = new TranslateTransform();
        stretch = new ScaleTransform();
        knob.RenderTransform = new TransformGroup { Children = { stretch, position } };
        UpdateKnob(animate: false);
    }

    protected override void OnToggle()
    {
        isToggleInteraction = true;
        try
        {
            base.OnToggle();
        }
        finally
        {
            isToggleInteraction = false;
        }
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsCheckedProperty)
            UpdateKnob(isToggleInteraction && IsLoaded && IsVisible && IsEnabled && SystemParameters.ClientAreaAnimation);
        else if ((e.Property == IsEnabledProperty || e.Property == IsVisibleProperty) && e.NewValue is false)
            UpdateKnob(animate: false);
    }

    private void UpdateKnob(bool animate)
    {
        if (position is null || stretch is null)
            return;

        var previousX = position.X;
        var previousScale = stretch.ScaleX;
        position.BeginAnimation(TranslateTransform.XProperty, null);
        stretch.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        position.X = IsChecked == true ? 20 : 0;
        if (!animate)
            return;

        position.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(previousX, position.X, MotionDuration)
        {
            EasingFunction = new BackEase { Amplitude = .5, EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
        stretch.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop,
            KeyFrames =
            {
                new LinearDoubleKeyFrame(previousScale, TimeSpan.Zero),
                new LinearDoubleKeyFrame(1.28, TimeSpan.FromMilliseconds(70)),
                new LinearDoubleKeyFrame(1, MotionDuration)
            }
        });
    }
}
