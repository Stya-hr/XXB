using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OpenCvSharp;

namespace XXB.Windows.Inference;

internal sealed record RuntimeDownload(string Name, string Url);

internal sealed record RuntimeCheckResult(
    string Name,
    string Status,
    string Detail,
    RuntimeDownload[] Downloads,
    NvidiaGpuInfo[]? NvidiaDevices = null,
    int? DriverCudaApiVersion = null);

internal static class RuntimeEnvironmentCheck
{
    internal const string WorkerArgument = "--check-runtime-component";
    private const string ResultPrefix = "XXB_RUNTIME_RESULT=";
    private const string VisualCppUrl = "https://aka.ms/vc14/vc_redist.x64.exe";
    private const string NvidiaDriverUrl = "https://www.nvidia.com/Download/index.aspx";
    private const string WindowsUpdateUri = "ms-settings:windowsupdate";

    private enum Probe { VisualCpp, OpenCv, Cpu, DirectMl, Nvidia, Cuda, TensorRt }

    internal static async Task RunAsync(Action<RuntimeCheckResult> report, CancellationToken ct)
    {
        report(SystemResult());
        RuntimeCheckResult? driver = null;
        RuntimeCheckResult? cuda = null;
        NvidiaBackendCompatibility? compatibility = null;
        foreach (var probe in Enum.GetValues<Probe>())
        {
            ct.ThrowIfCancellationRequested();
            RuntimeCheckResult result;
            if (probe is Probe.Cuda or Probe.TensorRt)
            {
                if (driver is { Status: not "通过" })
                {
                    result = Result(probe, "不可用", "需要可用的 NVIDIA 显卡及驱动。可选择检查通过的 DirectML 或 CPU。");
                }
                else
                {
                    compatibility ??= NvidiaGpuCompatibility.Evaluate(driver?.DriverCudaApiVersion, driver?.NvidiaDevices ?? []);
                    var supported = probe == Probe.Cuda ? compatibility.CudaSupported : compatibility.TensorRtSupported;
                    var detail = probe == Probe.Cuda ? compatibility.CudaDetail : compatibility.TensorRtDetail;
                    result = supported
                        ? await RunIsolatedAsync(probe, ct)
                        : Result(probe, "不兼容", detail);
                }
            }
            else
            {
                result = await RunIsolatedAsync(probe, ct);
            }
            if (probe == Probe.Nvidia)
                driver = result;
            if (probe == Probe.Cuda)
                cuda = result;
            if (probe == Probe.TensorRt && compatibility?.TensorRtSupported == true &&
                result.Status == "通过" && cuda is { Status: not "通过" })
                result = result with { Status = "需要修复", Detail = "TensorRT 测试通过，但正常推理所需的 CUDA 回退不可用。请查看 CUDA 推理的检查结果。" };
            report(result);
        }
    }

    private static RuntimeCheckResult SystemResult()
    {
        var supported = RuntimeInformation.ProcessArchitecture == Architecture.X64 && OperatingSystem.IsWindowsVersionAtLeast(10);
        return new("Windows 与 .NET", supported ? "通过" : "不可用",
            $"{RuntimeInformation.OSDescription}，系统 {RuntimeInformation.OSArchitecture}，进程 {RuntimeInformation.ProcessArchitecture}，{RuntimeInformation.FrameworkDescription}", []);
    }

    private static async Task<RuntimeCheckResult> RunIsolatedAsync(Probe probe, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var start = NvidiaOnnxSession.CreateWorkerStartInfo();
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.StandardOutputEncoding = Encoding.UTF8;
            start.StandardErrorEncoding = Encoding.UTF8;
            start.ArgumentList.Add(WorkerArgument);
            start.ArgumentList.Add(probe.ToString());
            using var worker = Process.Start(start) ?? throw new InvalidOperationException("无法启动诊断进程。");
            var output = worker.StandardOutput.ReadToEndAsync();
            var errors = worker.StandardError.ReadToEndAsync();
            try
            {
                await worker.WaitForExitAsync(timeout.Token);
                var encoded = (await output).Split('\n').LastOrDefault(line => line.StartsWith(ResultPrefix, StringComparison.Ordinal));
                if (encoded is not null && JsonSerializer.Deserialize<RuntimeCheckResult>(encoded[ResultPrefix.Length..]) is { } result)
                    return result;
                var detail = (await errors).Trim();
                throw new InvalidOperationException(detail.Length > 0 ? detail : $"诊断进程退出（{worker.ExitCode}）。");
            }
            finally
            {
                if (!worker.HasExited)
                {
                    try { worker.Kill(); } catch (InvalidOperationException) { }
                    await worker.WaitForExitAsync(CancellationToken.None);
                }
                await Task.WhenAll(output, errors);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return Result(probe, "检查失败", error is OperationCanceledException ? "诊断进程响应超时。" : error.GetBaseException().Message);
        }
    }

    internal static int RunWorker(string name)
    {
        if (!Enum.TryParse<Probe>(name, out var probe) || !Enum.IsDefined(probe))
            return 1;
        RuntimeCheckResult result;
        try
        {
            result = probe switch
            {
                Probe.VisualCpp => ProbeVisualCpp(),
                Probe.OpenCv => Result(probe, "通过", $"已加载 OpenCV {Cv2.GetVersionString()}。"),
                Probe.Nvidia => ProbeNvidia(),
                Probe.Cpu => ProbeInference(probe, OnnxBackend.CPU),
                Probe.DirectMl => ProbeInference(probe, OnnxBackend.DirectML),
                Probe.Cuda => ProbeInference(probe, OnnxBackend.CUDA),
                Probe.TensorRt => ProbeInference(probe, OnnxBackend.TensorRT),
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
        }
        catch (Exception error)
        {
            result = Result(probe, "不可用", error is DllNotFoundException or BadImageFormatException
                ? error.Message
                : error.GetBaseException().Message, FailureLinks(probe));
        }
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine(ResultPrefix + JsonSerializer.Serialize(result));
        return 0;
    }

    private static RuntimeCheckResult ProbeVisualCpp()
    {
        string[] required = ["VCRUNTIME140.dll", "VCRUNTIME140_1.dll", "MSVCP140.dll"];
        var missing = required.Where(library => !CanLoad(library)).ToArray();
        return missing.Length == 0
            ? Result(Probe.VisualCpp, "通过", "所需的 x64 DLL 已加载。")
            : Result(Probe.VisualCpp, "缺少运行库", string.Join("、", missing), FailureLinks(Probe.VisualCpp));
    }

    private static bool CanLoad(string library)
    {
        if (!NativeLibrary.TryLoad(library, typeof(RuntimeEnvironmentCheck).Assembly,
                DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32, out var handle))
            return false;
        NativeLibrary.Free(handle);
        return true;
    }

    private static RuntimeCheckResult ProbeNvidia()
    {
        var adapters = new List<string>();
        var hasNvidiaAdapter = false;
        for (uint index = 0; ; index++)
        {
            var display = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, index, ref display, 0))
                break;
            if (!string.IsNullOrWhiteSpace(display.Name) && !adapters.Contains(display.Name))
                adapters.Add(display.Name);
            hasNvidiaAdapter |= display.Id?.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase) == true;
        }
        var detected = adapters.Count == 0 ? "" : $" 当前显示适配器：{string.Join("、", adapters)}。";
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, "nvcuda.dll")))
            return hasNvidiaAdapter
                ? Result(Probe.Nvidia, "缺少驱动", "未找到 NVIDIA CUDA 驱动。" + detected, FailureLinks(Probe.Nvidia))
                : Result(Probe.Nvidia, "不可用", "未检测到可用的 NVIDIA CUDA 驱动。" + detected);
        var init = CuInit(0);
        if (init == 100)
            return Result(Probe.Nvidia, "不可用", "NVIDIA 驱动未发现可用的 CUDA 显卡。" + detected);
        if (init != 0 || CuDeviceGetCount(out var count) != 0 || count == 0)
            return Result(Probe.Nvidia, "驱动检查失败", $"CUDA 驱动无法初始化（代码 {init}）。" + detected, FailureLinks(Probe.Nvidia));
        int? driverCudaApiVersion = CuDriverGetVersion(out var driver) == 0 ? driver : null;
        List<NvidiaGpuInfo> devices = [];
        for (var index = 0; index < count; index++)
        {
            if (CuDeviceGet(out var device, index) != 0)
                continue;
            var gpu = new StringBuilder(128);
            var name = CuDeviceGetName(gpu, gpu.Capacity, device) == 0 ? gpu.ToString() : $"NVIDIA GPU {index}";
            if (CuDeviceComputeCapability(out var major, out var minor, device) == 0)
                devices.Add(new(name, major, minor));
        }
        var primary = devices.FirstOrDefault();
        var capability = primary is null ? "" : $"，默认设备 SM {primary.ComputeCapabilityMajor}.{primary.ComputeCapabilityMinor}";
        var version = driverCudaApiVersion is { } cudaVersion
            ? $"，驱动支持 CUDA {cudaVersion / 1000}.{cudaVersion % 1000 / 10}"
            : "，无法读取驱动 CUDA API 版本";
        return new( "NVIDIA 显卡与驱动", "通过",
            $"{primary?.Name ?? "NVIDIA GPU"}（共 {count} 个 CUDA 设备{capability}{version}）",
            [], devices.ToArray(), driverCudaApiVersion);
    }

    private static RuntimeCheckResult ProbeInference(Probe probe, OnnxBackend backend)
    {
        if (backend is OnnxBackend.CUDA or OnnxBackend.TensorRT)
        {
            var directory = NvidiaRuntimePackages.NvidiaDirectory;
            string[] components = backend == OnnxBackend.CUDA
                ? ["onnxruntime.dll", "onnxruntime_providers_shared.dll", "onnxruntime_providers_cuda.dll"]
                : ["onnxruntime.dll", "onnxruntime_providers_shared.dll", "onnxruntime_providers_tensorrt.dll", "onnxruntime_providers_cuda.dll"];
            if (components.Any(component => !File.Exists(Path.Combine(directory, component))))
                return Result(probe, "程序组件缺失", "未安装 XXB 的 NVIDIA 推理组件，请使用独立 CUDA/TensorRT 安装器。");
            var missing = NvidiaRuntimePackages.All
                .Where(package => backend == OnnxBackend.TensorRT || package.Id is not ("tensorrt" or "nvrtc"))
                .Where(package => package.Libraries.Any(library => !CanFindNvidiaLibrary(library))).ToArray();
            if (missing.Length > 0)
                return Result(probe, "缺少运行库",
                    $"{string.Join("、", missing.Select(package => package.Name))}。请使用独立 NVIDIA 安装器安装或修复运行库。");
            NvidiaOnnxSession.ConfigureWorkerRuntime();
        }
        OnnxModel.ProbeBackend(backend);
        return Result(probe, "通过", "已在此设备上完成一次测试推理。");
    }

    private static bool CanFindNvidiaLibrary(string library)
    {
        var paths = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];
        return File.Exists(Path.Combine(Environment.SystemDirectory, library)) ||
            paths.Any(path => File.Exists(Path.Combine(path.Trim().Trim('"'), library)));
    }

    private static RuntimeDownload[] FailureLinks(Probe probe) => probe switch
    {
        Probe.VisualCpp => [new("官方下载", VisualCppUrl)],
        Probe.Nvidia => [new("下载 NVIDIA 驱动", NvidiaDriverUrl)],
        Probe.DirectMl => [new("Windows 更新", WindowsUpdateUri)],
        _ => []
    };

    private static RuntimeCheckResult Result(Probe probe, string status, string detail, RuntimeDownload[]? downloads = null)
    {
        var name = probe switch
        {
            Probe.VisualCpp => "Visual C++ x64",
            Probe.Nvidia => "NVIDIA 显卡与驱动",
            Probe.DirectMl => "DirectML 推理",
            Probe.TensorRt => "TensorRT 推理",
            Probe.Cuda => "CUDA 推理",
            Probe.Cpu => "CPU 推理",
            _ => "OpenCV"
        };
        return new(name, status, detail, downloads ?? []);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        internal int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Name;
        internal uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Key;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice display, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll", EntryPoint = "cuInit")]
    private static extern int CuInit(uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetCount")]
    private static extern int CuDeviceGetCount(out int count);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGet")]
    private static extern int CuDeviceGet(out int device, int ordinal);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetName")]
    private static extern int CuDeviceGetName(StringBuilder name, int length, int device);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceComputeCapability")]
    private static extern int CuDeviceComputeCapability(out int major, out int minor, int device);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll", EntryPoint = "cuDriverGetVersion")]
    private static extern int CuDriverGetVersion(out int version);
}
