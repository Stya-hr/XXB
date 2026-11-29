using System.Windows;
using XXB.Desktop.Controls;

namespace XXB.Desktop.Views;

public partial class CatalogDeleteDialog : WorkbenchWindow
{
    internal CatalogDeleteDialog(string name)
    {
        InitializeComponent();
        ConfirmMessage.Text = $"确认删除“{name}”吗？";
        Loaded += (_, _) => CancelButton.Focus();
    }

    private void Cancel(object sender, RoutedEventArgs args) => DialogResult = false;

    private void Confirm(object sender, RoutedEventArgs args) => DialogResult = true;
}
