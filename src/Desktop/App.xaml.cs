using System.Windows;
using XXB.Desktop.Session;
using XXB.Desktop.Themes;
using XXB.Desktop.ViewModels;
using XXB.Windows.Storage;

namespace XXB.Desktop;

public partial class App : Application
{
    private IDisposable? workingSession;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!StartupElevation.TryEnsure(e.Args))
        {
            Shutdown();
            return;
        }

        IWorkbenchSession session = e.Args.Contains("--ui-preview")
            ? new PreviewSession()
            : new WorkingSession(PortableStore.ForApplication(e.Args.Contains("--development")));
        ThemeManager.ApplyStartupDefault();
        AccentThemeManager.Apply(session.AccentThemeKey);
        workingSession = session as IDisposable;
        MainWindow = new MainWindow { DataContext = new WorkbenchViewModel(session) };
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.StopWatchingSystemTheme();
        workingSession?.Dispose();
        base.OnExit(e);
    }
}
