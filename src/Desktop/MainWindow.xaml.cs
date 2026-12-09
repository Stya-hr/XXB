using System.ComponentModel;
using System.Reflection;
using System.Windows;
using XXB.Desktop.Controls;
using XXB.Desktop.Session;
using XXB.Desktop.ViewModels;
using XXB.Desktop.Views;

namespace XXB.Desktop;

public partial class MainWindow : WorkbenchWindow
{
    private string? previousPage;
    private PreviewWindow? previewWindow;
    private OverlayWindow? overlayWindow;
    private FlowerHybridizationBoard? flowerHybridizationBoard;

    public MainWindow()
    {
        InitializeComponent();
        // 版本号来自 Desktop.csproj 的 <Version>，与更新检查里显示的三段格式保持一致。
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        Title = version is null
            ? "XXB"
            : $"XXB {version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UnregisterModuleHotkeys();
        if (e.OldValue is WorkbenchViewModel oldViewModel)
        {
            oldViewModel.PropertyChanged -= OnViewModelChanged;
            oldViewModel.PreviewRegionRequested -= OnPreviewRegionRequested;
        }
        if (e.NewValue is WorkbenchViewModel viewModel)
        {
            previousPage = viewModel.Page;
            viewModel.PropertyChanged += OnViewModelChanged;
            viewModel.PreviewRegionRequested += OnPreviewRegionRequested;
            UpdatePageContent(viewModel);
            UpdatePreviewWindow(viewModel);
            RestoreModuleHotkeys(viewModel);
        }
    }

    private void OnPreviewRegionRequested(RecognitionRegion kind)
    {
        if (DataContext is WorkbenchViewModel viewModel)
        {
            viewModel.Session.SetPreview(true);
            previewWindow?.OpenRegionPicker(kind);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not WorkbenchViewModel viewModel)
            return;
        if (previousPage != viewModel.Page)
        {
            previousPage = viewModel.Page;
            PageScroll.ScrollToTop();
        }
        UpdatePageContent(viewModel);
        UpdatePreviewWindow(viewModel);
        UpdateOverlayWindow(viewModel);
    }

    private void UpdatePageContent(WorkbenchViewModel viewModel)
    {
        if (viewModel.Page == "FlowerHybridization")
        {
            if (flowerHybridizationBoard is null)
            {
                flowerHybridizationBoard = new FlowerHybridizationBoard();
                FlowerHybridizationHost.Content = flowerHybridizationBoard;
            }

            StandardPageContent.Visibility = Visibility.Collapsed;
            FlowerHybridizationHost.Visibility = Visibility.Visible;
            return;
        }

        StandardPageContent.Visibility = Visibility.Visible;
        FlowerHybridizationHost.Visibility = Visibility.Collapsed;
    }

    private void UpdatePreviewWindow(WorkbenchViewModel viewModel)
    {
        if (viewModel.PreviewVisible && previewWindow is null)
        {
            var window = new PreviewWindow(viewModel.Session, () => viewModel.SelectedFishingTemplate);
            previewWindow = window;
            window.Closed += (_, _) =>
            {
                previewWindow = null;
                viewModel.Session.SetPreview(false);
            };
            window.Show();
        }
        else if (!viewModel.PreviewVisible)
        {
            previewWindow?.Close();
        }
    }

    private void UpdateOverlayWindow(WorkbenchViewModel viewModel)
    {
        if (viewModel.OverlayVisible && overlayWindow is null)
        {
            var window = new OverlayWindow(viewModel.Session);
            overlayWindow = window;
            window.Closed += (_, _) =>
            {
                overlayWindow = null;
                viewModel.Session.SetOverlay(false);
            };
            window.Show();
        }
        else if (!viewModel.OverlayVisible)
        {
            overlayWindow?.Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
        {
            ReleaseModuleHotkeys();
            previewWindow?.Close();
            overlayWindow?.Close();
        }
    }
}
