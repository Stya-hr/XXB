using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using XXB.Desktop.Controls;
using XXB.Windows.Inference;

namespace XXB.Desktop.Views;

internal partial class RuntimeEnvironmentDialog : WorkbenchWindow
{
    private readonly ObservableCollection<RuntimeCheckResult> results = [];
    private CancellationTokenSource? operation;

    internal RuntimeEnvironmentDialog()
    {
        InitializeComponent();
        ResultsList.ItemsSource = results;
        ContentRendered += StartCheck;
    }

    private async void StartCheck(object? sender, EventArgs e)
    {
        ContentRendered -= StartCheck;
        await CheckAsync();
    }

    private async void RepeatCheck(object sender, RoutedEventArgs e) => await CheckAsync();

    private Task CheckAsync(string? prefix = null) => RunAsync("正在检查运行环境…", async ct =>
    {
        results.Clear();
        await RuntimeEnvironmentCheck.RunAsync(results.Add, ct);
        var passed = results.Count(result => result.Status == "通过");
        return $"{prefix}检查完成，{passed}/{results.Count} 项通过。";
    });

    private async Task RunAsync(string status, Func<CancellationToken, Task<string>> run)
    {
        if (operation is not null)
            return;
        using var source = new CancellationTokenSource();
        operation = source;
        RestartButton.IsEnabled = false;
        CheckStatus.Text = status;
        try { CheckStatus.Text = await run(source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception error) { CheckStatus.Text = error.GetBaseException().Message; }
        finally
        {
            operation = null;
            RestartButton.IsEnabled = true;
        }
    }

    private void OpenDownload(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string url)
            return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception error) { CheckStatus.Text = $"无法打开下载入口。{error.Message}"; }
    }

    protected override void OnClosed(EventArgs e)
    {
        operation?.Cancel();
        base.OnClosed(e);
    }
}
