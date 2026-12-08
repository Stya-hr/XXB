using System.ComponentModel;
using System.Windows;
using XXB.Desktop.Session;
using XXB.Desktop.Themes;
using XXB.Desktop.Updates;
using XXB.Desktop.ViewModels;
using XXB.Desktop.Views;
using XXB.Windows.Inference;
using XXB.Windows.Storage;

namespace XXB.Desktop;

public partial class App : Application
{
    private WorkingSession? workingSession;
    private TrayIconService? trayIcon;
    private bool closingSession;
    private bool sessionClosed;
    private bool exitRequested;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is [RuntimeEnvironmentCheck.WorkerArgument, var component])
        {
            Shutdown(RuntimeEnvironmentCheck.RunWorker(component));
            return;
        }
        if (e.Args is [NvidiaOnnxSession.WorkerArgument, var channel, var backend, var model, var cacheDirectory])
        {
            Shutdown(NvidiaOnnxSession.RunWorker(channel, backend, model, cacheDirectory));
            return;
        }
        base.OnStartup(e);
        if (!StartupElevation.TryEnsure(e.Args, out var relaunchStarted))
        {
            if (!relaunchStarted)
                UpdateService.SignalUpdatedStartup(e.Args, succeeded: false);
            Shutdown();
            return;
        }

        IWorkbenchSession session = e.Args.Contains("--ui-preview")
            ? new PreviewSession()
            : new WorkingSession(PortableStore.ForApplication(e.Args.Contains("--development")));
        ThemeManager.ApplyStartupDefault();
        AccentThemeManager.Apply(session.AccentThemeKey);
        workingSession = session as WorkingSession;

        var restoreShutdownMode = false;
        var originalShutdownMode = ShutdownMode;
        if (workingSession is { HasSeenOpenSourceNotice: false } firstRunSession)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!FirstRunNoticeDialog.IsAcknowledged(new FirstRunNoticeDialog().ShowDialog()))
            {
                UpdateService.SignalUpdatedStartup(e.Args, succeeded: false);
                Shutdown();
                return;
            }

            firstRunSession.MarkOpenSourceNoticeSeen();
            restoreShutdownMode = true;
        }

        var viewModel = new WorkbenchViewModel(session);
        MainWindow = new MainWindow { DataContext = viewModel };
        if (workingSession is not null)
        {
            MainWindow.Closing += OnMainWindowClosing;
            MainWindow.StateChanged += OnMainWindowStateChanged;
            SessionEnding += OnSessionEnding;
            trayIcon = new TrayIconService(MainWindow, RestoreMainWindow, ExitFromTray);
            viewModel.InitializeUpdates(enabled: true);
        }
        else
        {
            viewModel.InitializeUpdates(enabled: false);
        }
        MainWindow.Show();
        viewModel.StartUpdateChecks();
        UpdateService.SignalUpdatedStartup(e.Args, succeeded: true);
        if (restoreShutdownMode)
            ShutdownMode = originalShutdownMode;
    }

    private async void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (sessionClosed || workingSession is not { } session || sender is not Window window)
            return;

        var viewModel = window.DataContext as WorkbenchViewModel;
        if (!exitRequested && viewModel?.IsUpdateRestartPending != true && trayIcon?.IsAvailable == true)
        {
            e.Cancel = true;
            window.Hide();
            return;
        }

        e.Cancel = true;
        if (closingSession)
            return;
        closingSession = true;
        var updateRestartPending = viewModel?.PrepareForApplicationClosing() == true;

        await System.Windows.Threading.Dispatcher.Yield();
        var cleanupFailure = await session.ShutdownAsync();
        if (cleanupFailure is not null && !updateRestartPending)
            MessageBox.Show(window, cleanupFailure, "日志清理", MessageBoxButton.OK, MessageBoxImage.Warning);

        trayIcon?.Dispose();
        trayIcon = null;
        sessionClosed = true;
        window.Close();
    }

    private void OnMainWindowStateChanged(object? sender, EventArgs e)
    {
        if (sender is Window window &&
            window.WindowState == WindowState.Minimized &&
            trayIcon?.IsAvailable == true)
        {
            window.Hide();
        }
    }

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        exitRequested = true;
    }

    private void RestoreMainWindow()
    {
        if (MainWindow is not { } window)
            return;

        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        if (!window.IsVisible)
            window.Show();
        window.Activate();
    }

    private void ExitFromTray()
    {
        exitRequested = true;
        MainWindow?.Close();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        trayIcon?.Dispose();
        trayIcon = null;
        ThemeManager.StopWatchingSystemTheme();
        workingSession?.Dispose();
        base.OnExit(e);
    }
}
