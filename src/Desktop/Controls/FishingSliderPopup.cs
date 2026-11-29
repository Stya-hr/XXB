using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace XXB.Desktop.Controls;

public sealed class FishingSliderPopup : Popup
{
    private Window? owner;
    private DispatcherOperation? pendingOpen;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != PlacementTargetProperty)
            return;

        Close();
        if (e.OldValue is IntegerBox previous)
        {
            previous.GotKeyboardFocus -= OpenOnFocus;
            previous.LostKeyboardFocus -= CloseOnFocusLoss;
            previous.PreviewMouseLeftButtonDown -= OpenOnClick;
            previous.IsVisibleChanged -= CloseIfUnavailable;
            previous.IsEnabledChanged -= CloseIfUnavailable;
            previous.Unloaded -= Close;
        }
        if (e.NewValue is IntegerBox anchor)
        {
            anchor.GotKeyboardFocus += OpenOnFocus;
            anchor.LostKeyboardFocus += CloseOnFocusLoss;
            anchor.PreviewMouseLeftButtonDown += OpenOnClick;
            anchor.IsVisibleChanged += CloseIfUnavailable;
            anchor.IsEnabledChanged += CloseIfUnavailable;
            anchor.Unloaded += Close;
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        if (owner is null && PlacementTarget is { } anchor && Window.GetWindow(anchor) is { } window)
        {
            owner = window;
            owner.PreviewMouseDown += CloseOnOutsideClick;
            owner.PreviewKeyDown += CloseOnEscape;
            owner.Deactivated += Close;
            owner.LocationChanged += Close;
            owner.SizeChanged += Close;
            owner.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(CloseOnScroll));
        }
        base.OnOpened(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (owner is not null)
        {
            owner.PreviewMouseDown -= CloseOnOutsideClick;
            owner.PreviewKeyDown -= CloseOnEscape;
            owner.Deactivated -= Close;
            owner.LocationChanged -= Close;
            owner.SizeChanged -= Close;
            owner.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(CloseOnScroll));
            owner = null;
        }
        base.OnClosed(e);
    }

    private void OpenOnFocus(object sender, KeyboardFocusChangedEventArgs e) => Open();
    private void OpenOnClick(object sender, MouseButtonEventArgs e) => Open();

    private void Open()
    {
        if (!IsEnabled || IsOpen || pendingOpen is not null)
            return;

        // Let a keyboard-focused field scroll into view before placing the popup.
        pendingOpen = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            pendingOpen = null;
            if (IsEnabled && PlacementTarget is IntegerBox { IsVisible: true, IsEnabled: true, IsKeyboardFocused: true } anchor &&
                PresentationSource.FromVisual(anchor) is not null)
                SetCurrentValue(IsOpenProperty, true);
        }));
    }

    private void CloseOnFocusLoss(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Child?.IsKeyboardFocusWithin != true)
            Close(sender, e);
    }

    private void CloseIfUnavailable(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
            Close();
    }

    private void CloseOnOutsideClick(object sender, MouseButtonEventArgs e)
    {
        if (IsOpen && PlacementTarget is { } anchor && e.OriginalSource is Visual source &&
            anchor != source && !anchor.IsAncestorOf(source) && Child != source && Child?.IsAncestorOf(source) != true)
            Close(sender, e);
    }

    private void CloseOnEscape(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Close(sender, e);
    }

    private void CloseOnScroll(object sender, ScrollChangedEventArgs e)
    {
        if (IsOpen && PlacementTarget is { } anchor &&
            (e.VerticalChange != 0 || e.HorizontalChange != 0) &&
            e.OriginalSource is ScrollViewer pane && pane.IsAncestorOf(anchor))
            Close(sender, e);
    }

    private void Close(object? sender, EventArgs e) => Close();

    private void Close()
    {
        pendingOpen?.Abort();
        pendingOpen = null;
        SetCurrentValue(IsOpenProperty, false);
    }
}
