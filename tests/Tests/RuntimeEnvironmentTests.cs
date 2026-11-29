using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using XXB.Desktop;
using XXB.Desktop.Session;
using XXB.Desktop.ViewModels;
using XXB.Desktop.Views;
using XXB.Windows.Inference;

internal static partial class Program
{
    private static void TestRuntimeEnvironment(string[] archives)
    {
        var archiveDirectories = Environment.GetEnvironmentVariable("XXB_NVIDIA_RUNTIME_DIR");
        var root = Path.Combine(AppContext.BaseDirectory, $"runtime-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Check(NvidiaRuntimePackages.All.All(package => package.Sha256.Length == 64 &&
                  package.Sha256.All(Uri.IsHexDigit)), "every official archive has a complete SHA-256 digest");
            TestNvidiaGpuCompatibility();
            var invalid = Path.Combine(root, "unrecognized.zip");
            File.WriteAllText(invalid, "not an official ZIP");
            try
            {
                NvidiaRuntimePackages.Import(invalid, CancellationToken.None, Path.Combine(root, "runtime"));
                throw new InvalidOperationException("An unrecognized ZIP was accepted.");
            }
            catch (InvalidDataException) { }
            Check(!Directory.Exists(Path.Combine(root, "runtime")), "unknown ZIP is rejected before creating the runtime directory");

            var baseline = RunRuntimeChecks();
            Check(baseline.Count == 8 && baseline.Any(check => check is { Name: "CPU 推理", Status: "通过" }),
                "isolated checks return a complete report including an actual CPU run");
            Check(baseline.Any(check => check is { Name: "Visual C++ x64", Status: "通过" }) &&
                  baseline.Any(check => check is { Name: "OpenCV", Status: "通过" }), "native components actually load");
            foreach (var backend in new[] { "CUDA 推理", "TensorRT 推理" })
                Check(baseline.Single(check => check.Name == backend).Downloads.Length == 0,
                    $"NVIDIA dependency checks do not offer direct downloads for {backend}");

            if (archives.Length != 0)
            {
                var runtime = Path.Combine(root, "runtime");
                foreach (var archive in archives)
                    Console.WriteLine($"Imported {NvidiaRuntimePackages.Import(archive, CancellationToken.None, runtime)}");
                foreach (var package in NvidiaRuntimePackages.All)
                    Check(NvidiaRuntimePackages.IsInstalled(package, runtime), $"{package.Name} installation receipt matches its official archive");
                var cudart = Path.Combine(runtime, "cuda-runtime", "cudart64_12.dll");
                File.Delete(cudart);
                var cudaZip = archives.Single(path => Path.GetFileName(path).StartsWith("cuda_cudart-", StringComparison.Ordinal));
                Check(!NvidiaRuntimePackages.IsInstalled(
                    NvidiaRuntimePackages.All.Single(package => package.Id == "cuda-runtime"), runtime),
                    "a runtime package with a missing DLL is marked for repair");
                NvidiaRuntimePackages.Import(cudaZip, CancellationToken.None, runtime);
                Check(NvidiaRuntimePackages.IsInstalled(
                    NvidiaRuntimePackages.All.Single(package => package.Id == "cuda-runtime"), runtime),
                    "reimport restores a compatible runtime package receipt");
                Check(File.Exists(cudart), "importing the official ZIP again repairs an incomplete runtime");
                Environment.SetEnvironmentVariable("XXB_NVIDIA_RUNTIME_DIR",
                    string.Join(Path.PathSeparator, Directory.EnumerateDirectories(runtime)));

                var repaired = RunRuntimeChecks();
                foreach (var backend in new[] { "CPU 推理", "DirectML 推理", "CUDA 推理", "TensorRT 推理" })
                    Check(repaired.Any(check => check.Name == backend && check.Status == "通过"), $"{backend} runs after import");
            }

            TestRuntimeEnvironmentDialog();
        }
        finally
        {
            Environment.SetEnvironmentVariable("XXB_NVIDIA_RUNTIME_DIR", archiveDirectories);
            Directory.Delete(root, recursive: true);
        }
        Console.WriteLine("PASS runtime environment checks and settings dialog");
    }

    private static void TestNvidiaGpuCompatibility()
    {
        var pascal = NvidiaGpuCompatibility.Evaluate(12080, [new("GTX 1050 Ti", 6, 1)]);
        Check(pascal.CudaSupported && !pascal.TensorRtSupported &&
              pascal.TensorRtDetail.Contains("SM 7.5", StringComparison.Ordinal),
            "Pascal SM 6.1 can use CUDA 12.8 but is rejected for TensorRT 10.9 before downloading TRT files");
        var cudaPackages = NvidiaRuntimePackages.ForTensorRt(includeTensorRt: false);
        Check(cudaPackages.All(package => package.Id is not ("tensorrt" or "nvrtc")) &&
              cudaPackages.Any(package => package.Id == "cudnn"),
            "CUDA-only installs retain CUDA/cuDNN dependencies but skip NVRTC and TensorRT packages");

        var oldDriver = NvidiaGpuCompatibility.Evaluate(12070, [new("RTX 4090", 8, 9)]);
        Check(!oldDriver.CudaSupported && !oldDriver.TensorRtSupported,
            "driver CUDA API below 12.8 blocks both NVIDIA runtime options");

        var minimumTensorRt = NvidiaGpuCompatibility.Evaluate(12080, [new("Turing GPU", 7, 5)]);
        Check(minimumTensorRt.CudaSupported && minimumTensorRt.TensorRtSupported,
            "TensorRT 10.9 compatibility accepts the SM 7.5 boundary");
    }

    private static List<RuntimeCheckResult> RunRuntimeChecks()
    {
        List<RuntimeCheckResult> results = [];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        RuntimeEnvironmentCheck.RunAsync(results.Add, timeout.Token).GetAwaiter().GetResult();
        foreach (var result in results)
            Console.WriteLine($"{result.Name}: {result.Status} ({result.Detail})");
        return results;
    }

    private static void TestRuntimeEnvironmentDialog()
    {
        var app = new App();
        app.InitializeComponent();
        var vm = new WorkbenchViewModel(new PreviewSession());
        var window = new MainWindow { DataContext = vm };
        app.MainWindow = window;
        window.Show();
        try
        {
            vm.Navigate.Execute("Settings");
            Button? button = null;
            Check(PumpUntil(() => (button = FindVisual<Button>(window,
                control => AutomationProperties.GetAutomationId(control) == "CheckRuntimeEnvironment")) is { IsEnabled: true, IsVisible: true }, 3000),
                "settings displays the enabled check button");
            Exception? dialogFailure = null;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                RuntimeEnvironmentDialog? dialog = null;
                try
                {
                    Check(PumpUntil(() => (dialog = app.Windows.OfType<RuntimeEnvironmentDialog>().SingleOrDefault()) is
                        { IsLoaded: true, IsVisible: true }, 3000), "settings opens the runtime dialog");
                    Check(dialog!.Owner == window, "runtime dialog belongs to the main window");
                    Check(PumpUntil(() => dialog!.CheckStatus.Text.Contains("检查完成", StringComparison.Ordinal), 90000),
                        "the modal report completes");
                    Check(dialog!.ResultsList.Items.Count == 8 && dialog.RestartButton.IsEnabled &&
                        dialog.FindName("ImportButton") is null,
                        "report displays all results and keeps recheck without a ZIP import action");
                    dialog.RestartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!dialog.RestartButton.IsEnabled && PumpUntil(() => dialog.RestartButton.IsEnabled &&
                        dialog.ResultsList.Items.Count == 8, 90000), "recheck refreshes the report in the same window");
                }
                catch (Exception error) { dialogFailure = error; }
                finally { dialog?.Close(); }
            });
            button!.Command.Execute(button.CommandParameter);
            if (dialogFailure is not null)
                throw new InvalidOperationException("Runtime dialog verification failed.", dialogFailure);
        }
        finally
        {
            window.Close();
        }
    }
}
