using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace XXB.Desktop.Controls;

public sealed class CommitSlider : Slider
{
    public static readonly DependencyProperty PreviewBoxProperty = DependencyProperty.Register(
        nameof(PreviewBox), typeof(IntegerBox), typeof(CommitSlider));

    public IntegerBox? PreviewBox
    {
        get => (IntegerBox?)GetValue(PreviewBoxProperty);
        set => SetValue(PreviewBoxProperty, value);
    }

    private bool dragging;
    private DispatcherOperation? pendingCommit;

    protected override void OnThumbDragStarted(DragStartedEventArgs e)
    {
        dragging = true;
        base.OnThumbDragStarted(e);
    }

    protected override void OnThumbDragCompleted(DragCompletedEventArgs e)
    {
        base.OnThumbDragCompleted(e);
        dragging = false;
        Commit();
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        if (dragging)
            PreviewBox?.PreviewValue((int)Math.Round(newValue));
        if (!dragging && IsLoaded && pendingCommit is null)
            pendingCommit = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(Commit));
    }

    private void Commit()
    {
        pendingCommit?.Abort();
        pendingCommit = null;
        var binding = GetBindingExpression(ValueProperty);
        binding?.UpdateSource();
        if (PreviewBox is { } box)
        {
            binding?.UpdateTarget();
            box.RestoreValue();
        }
    }
}
