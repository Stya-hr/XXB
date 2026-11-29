using System.Windows;
using System.Windows.Controls;
using XXB.Desktop.ViewModels;

namespace XXB.Desktop.Controls;

internal partial class ModuleHotkeyEditor : UserControl
{
    public ModuleHotkeyEditor() => InitializeComponent();

    private void EditHotkey(object sender, RoutedEventArgs e)
    {
        if (DataContext is ModuleRow module && Window.GetWindow(this) is MainWindow window)
            window.EditModuleHotkey(module);
    }

    private void ClearHotkey(object sender, RoutedEventArgs e)
    {
        EditButton.Focus();
        if (DataContext is ModuleRow module && Window.GetWindow(this) is MainWindow window)
            module.SetHotkeyError(window.ChangeModuleHotkey(module, null));
    }
}
