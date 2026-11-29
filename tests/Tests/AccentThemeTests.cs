using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using XXB.Desktop;
using XXB.Desktop.Session;
using XXB.Desktop.Themes;
using XXB.Desktop.ViewModels;
using XXB.Windows.Storage;

internal static partial class Program
{
    private static void TestAccentThemes()
    {
        var root = Path.Combine(AppContext.BaseDirectory, $"accent-theme-test-{Guid.NewGuid():N}");
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        MainWindow? window = null;

        try
        {
            var store = new PortableStore(root);
            using (var session = new WorkingSession(store))
            {
                Check(AccentThemeManager.Choices.Count == 5, "five accent presets are available");
                Check(session.AccentThemeKey == AccentThemeManager.DefaultKey, "legacy settings default to brand pink");
                session.SetAccentThemeKey("unknown");
                Check(session.AccentThemeKey == AccentThemeManager.DefaultKey, "unknown accent keys are ignored");

                AccentThemeManager.Apply(session.AccentThemeKey);
                var viewModel = new WorkbenchViewModel(session);
                window = new MainWindow { DataContext = viewModel };
                app.MainWindow = window;
                window.Show();
                window.UpdateLayout();
                viewModel.Navigate.Execute("Settings");
                window.UpdateLayout();

                var selector = FindVisual<ComboBox>(window,
                    item => AutomationProperties.GetAutomationId(item) == "AccentThemeSelector")
                    ?? throw new Exception("Accent theme selector missing.");
                Check(selector.Items.Count == 5 && Equals(selector.SelectedValue, AccentThemeManager.DefaultKey),
                    "settings shows the selected accent and all presets");

                selector.SelectedValue = "ocean";
                window.UpdateLayout();
                var expected = AccentThemeManager.Get("ocean").Accent;
                var settingsNav = FindVisual<Button>(window, item => Equals(item.CommandParameter, "Settings"));
                Check(viewModel.AccentThemeKey == "ocean" && session.AccentThemeKey == "ocean",
                    "choosing an accent updates the selected setting");
                Check(app.Resources["Accent"] is SolidColorBrush accent && accent.Color == expected &&
                    settingsNav?.Foreground is SolidColorBrush foreground && foreground.Color == expected,
                    "the application resource and selected navigation update immediately");
                window.Close();
                window = null;
            }

            using var restored = new WorkingSession(store);
            Check(restored.AccentThemeKey == "ocean", "the chosen accent persists across sessions");
            var settings = store.Read<JsonElement>("config/settings.json");
            Check(settings.GetProperty("AccentThemeKey").GetString() == "ocean",
                "the accent key is saved in the existing settings file");
        }
        finally
        {
            window?.Close();
            app.Shutdown();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }

        Console.WriteLine("PASS accent preset selection, runtime refresh and persistence");
    }
}
