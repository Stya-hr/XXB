using System.ComponentModel;
using System.Windows;
using XXB.Desktop.Updates;

namespace XXB.Desktop.ViewModels;

internal sealed partial class WorkbenchViewModel
{
    private UpdateService? updateService;
    private bool updateBusy;
    private string updateStatus = "自动更新仅适用于便携版。";
    private string updateReleaseNotes = "";

    public UiCommand CheckForUpdates { get; private set; } = null!;
    public string UpdateStatus => updateStatus;
    public string UpdateReleaseNotes => updateReleaseNotes;

    internal void InitializeUpdates(bool enabled)
    {
        updateService = enabled ? UpdateService.CreateForPortableInstall() : null;
        CheckForUpdates = new UiCommand(_ => _ = CheckForUpdatesAsync(), () => !updateBusy && updateService is not null);

        if (updateService is null)
        {
            SetUpdateStatus(enabled ? "当前安装不支持自动更新。" : "自动更新仅适用于便携版。");
            return;
        }

        SetUpdateStatus($"正在检查更新（当前版本 {updateService.CurrentVersion}）…");
        _ = CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (updateService is null || updateBusy)
            return;

        updateBusy = true;
        RefreshUpdateCommands();
        SetUpdateReleaseNotes("");
        SetUpdateStatus("正在检查更新…");
        try
        {
            var result = await updateService.CheckAsync();
            SetUpdateReleaseNotes(result.ReleaseNotes is { Length: > 0 } notes
                ? notes
                : result.Update is null ? "" : "此版本没有可用的发行说明。");
            SetUpdateStatus(result.Update is null
                ? $"已是最新版本（{result.CurrentVersion}）。"
                : $"发现新版本 {result.Update.Version}，正在自动下载并安装。");
            if (result.Update is { } update)
                await DownloadAndApplyUpdateAsync(update);
        }
        catch (Exception error)
        {
            SetUpdateStatus($"检查更新失败：{error.Message}");
        }
        finally
        {
            updateBusy = false;
            RefreshUpdateCommands();
        }
    }

    private async Task DownloadAndApplyUpdateAsync(UpdateService.AvailableUpdate update)
    {
        try
        {
            if (updateService is null)
                return;

            var progress = new Progress<UpdateService.UpdateDownloadProgress>(value =>
            {
                var percent = value.TotalBytes is > 0
                    ? $" {Math.Clamp(value.BytesDownloaded * 100d / value.TotalBytes.Value, 0, 100):0}%"
                    : "";
                SetUpdateStatus($"正在下载 {value.AssetName}{percent}");
            });
            SetUpdateStatus("正在准备更新…");
            var downloaded = await updateService.DownloadAsync(update, progress);
            if (downloaded.FallbackMessage is { } fallback)
                SetUpdateStatus(fallback);

            updateService.StartUpdater(downloaded);
            SetUpdateStatus("更新包已校验，正在关闭并替换程序…");
            Application.Current.MainWindow?.Close();
        }
        catch (Exception error)
        {
            updateBusy = false;
            SetUpdateStatus($"更新失败：{error.Message}");
            MessageBox.Show(Application.Current.MainWindow, error.Message,
                "XXB 更新失败", MessageBoxButton.OK, MessageBoxImage.Error);
            RefreshUpdateCommands();
        }
    }

    private void SetUpdateStatus(string value)
    {
        if (updateStatus == value)
            return;

        updateStatus = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UpdateStatus)));
    }

    private void RefreshUpdateCommands()
    {
        CheckForUpdates.Requery();
    }

    private void SetUpdateReleaseNotes(string value)
    {
        if (updateReleaseNotes == value)
            return;

        updateReleaseNotes = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UpdateReleaseNotes)));
    }
}
