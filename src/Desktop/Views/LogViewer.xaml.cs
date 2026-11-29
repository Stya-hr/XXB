using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace XXB.Desktop.Views;

public partial class LogViewer : UserControl
{
    public static readonly DependencyProperty UnreadCountProperty =
        DependencyProperty.Register(nameof(UnreadCount), typeof(int), typeof(LogViewer), new PropertyMetadata(0));

    private INotifyCollectionChanged? observedLogs;
    private bool followsLatest = true;

    public LogViewer() => InitializeComponent();

    public int UnreadCount
    {
        get => (int)GetValue(UnreadCountProperty);
        private set => SetValue(UnreadCountProperty, value);
    }

    internal bool IsFollowingLatest => followsLatest;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ObserveLogs();
        QueueScrollToLatest();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (observedLogs is not null)
            observedLogs.CollectionChanged -= OnLogsChanged;
        observedLogs = null;
    }

    private void ObserveLogs()
    {
        if (LogItems.ItemsSource is not INotifyCollectionChanged collection || observedLogs == collection)
            return;
        if (observedLogs is not null)
            observedLogs.CollectionChanged -= OnLogsChanged;
        observedLogs = collection;
        observedLogs.CollectionChanged += OnLogsChanged;
    }

    private void OnLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            followsLatest = true;
            UnreadCount = 0;
            QueueScrollToLatest();
            return;
        }

        var added = e.NewItems?.Count ?? 0;
        if (added == 0)
            return;
        if (followsLatest)
            QueueScrollToLatest();
        else
            UnreadCount += added;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (IsAtLatest())
        {
            followsLatest = true;
            UnreadCount = 0;
        }
        else if (e.ExtentHeightChange == 0 && e.VerticalChange != 0)
        {
            followsLatest = false;
        }
    }

    private void OnJumpToLatest(object sender, RoutedEventArgs e)
    {
        followsLatest = true;
        UnreadCount = 0;
        QueueScrollToLatest();
    }

    private bool IsAtLatest() => LogScrollViewer.ScrollableHeight - LogScrollViewer.VerticalOffset <= 8;

    private void QueueScrollToLatest() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
    {
        if (IsLoaded && followsLatest)
            LogScrollViewer.ScrollToEnd();
    }));
}
