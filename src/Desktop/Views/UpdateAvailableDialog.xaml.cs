using System.Windows;
using XXB.Desktop.Controls;
using XXB.Desktop.Updates;

namespace XXB.Desktop.Views;

internal partial class UpdateAvailableDialog : WorkbenchWindow
{
    internal UpdateService.UpdateDownloadSource? SelectedSource { get; private set; }

    internal UpdateAvailableDialog(UpdateService.AvailableUpdate update, string? sourceWarning)
    {
        InitializeComponent();
        VersionText.Text = $"XXB {update.Version}";
        ReleaseNotesText.Text = update.ReleaseNotes is { Length: > 0 } notes
            ? notes
            : "此版本没有可用的发行说明。";
        GitCodeButton.IsEnabled = update.GitCode is not null;
        GitHubButton.IsEnabled = update.GitHub is not null;
        GitHubLinkText.Text = update.GitHubPackageUrl;
        CopyLinkButton.IsEnabled = true;
        SourceStatusText.Text = update.GitHub is null
            ? sourceWarning ?? "GitHub 备用线路暂不可用，请稍后在设置页重试。"
            : sourceWarning ?? "";
    }

    private void ChooseGitCode(object sender, RoutedEventArgs e) =>
        Choose(UpdateService.UpdateDownloadSource.GitCode);

    private void ChooseGitHub(object sender, RoutedEventArgs e) =>
        Choose(UpdateService.UpdateDownloadSource.GitHub);

    private void Choose(UpdateService.UpdateDownloadSource source)
    {
        SelectedSource = source;
        DialogResult = true;
    }

    private void CopyGitHubLink(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(GitHubLinkText.Text);
            CopyStatusText.Text = "链接已复制。";
        }
        catch (Exception error)
        {
            CopyStatusText.Text = $"复制失败：{error.Message}";
        }
    }
}
