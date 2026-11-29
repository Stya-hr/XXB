using System.Windows;
using XXB.Desktop.Controls;

namespace XXB.Desktop.Views;

public partial class FishingTemplateNameDialog : WorkbenchWindow
{
    internal FishingTemplateNameDialog(string title, string initialName)
    {
        InitializeComponent();
        Title = title;
        NameInput.Text = initialName;
        Loaded += (_, _) =>
        {
            NameInput.Focus();
            NameInput.SelectAll();
        };
    }

    internal string TemplateName => NameInput.Text.Trim();

    private void Confirm(object sender, RoutedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(NameInput.Text))
        {
            ErrorText.Text = "请输入模板名称。";
            NameInput.Focus();
            return;
        }

        DialogResult = true;
    }
}
