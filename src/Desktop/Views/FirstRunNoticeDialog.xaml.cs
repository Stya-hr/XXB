using System.Windows;
using XXB.Desktop.Controls;

namespace XXB.Desktop.Views;

internal partial class FirstRunNoticeDialog : WorkbenchWindow
{
    internal string NoticeMessage => MessageText.Text;
    internal static bool IsAcknowledged(bool? result) => result is true;

    public FirstRunNoticeDialog()
    {
        InitializeComponent();
    }

    private void Acknowledge(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Decline(object sender, RoutedEventArgs e) => DialogResult = false;
}
