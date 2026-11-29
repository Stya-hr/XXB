namespace XXB.Windows.Inference;

internal sealed record NvidiaGpuInfo(string Name, int ComputeCapabilityMajor, int ComputeCapabilityMinor);

internal sealed record NvidiaBackendCompatibility(
    bool CudaSupported,
    bool TensorRtSupported,
    string CudaDetail,
    string TensorRtDetail);

internal static class NvidiaGpuCompatibility
{
    internal const int MinimumCudaDriverApiVersion = 12080;
    internal const int MinimumCudaComputeCapabilityMajor = 5;
    internal const int MinimumTensorRtComputeCapabilityMajor = 7;
    internal const int MinimumTensorRtComputeCapabilityMinor = 5;

    internal static NvidiaBackendCompatibility Evaluate(int? driverCudaApiVersion, IReadOnlyList<NvidiaGpuInfo> devices)
    {
        if (devices.Count == 0)
        {
            const string noDevice = "未检测到可用的 NVIDIA CUDA 设备。";
            return new(false, false, noDevice, noDevice);
        }

        var device = devices[0];
        var capability = $"{device.ComputeCapabilityMajor}.{device.ComputeCapabilityMinor}";
        var driverReady = driverCudaApiVersion >= MinimumCudaDriverApiVersion;
        var cudaGpuReady = device.ComputeCapabilityMajor >= MinimumCudaComputeCapabilityMajor;
        var cudaSupported = driverReady && cudaGpuReady;
        var cudaDetail = !driverReady
            ? $"当前驱动支持 CUDA {FormatCudaVersion(driverCudaApiVersion)}；当前运行库需要 CUDA 12.8 兼容驱动（Windows 570.65 或更新）。"
            : !cudaGpuReady
                ? $"{device.Name} 的计算能力为 SM {capability}；CUDA 12.8 运行库要求至少 SM 5.0。"
                : $"{device.Name}（SM {capability}），驱动支持 CUDA {FormatCudaVersion(driverCudaApiVersion)}。";

        var tensorRtGpuReady = AtLeast(device, MinimumTensorRtComputeCapabilityMajor, MinimumTensorRtComputeCapabilityMinor);
        var tensorRtSupported = cudaSupported && tensorRtGpuReady;
        var tensorRtDetail = !cudaSupported
            ? $"TensorRT 需要 CUDA 12.8 兼容驱动；{cudaDetail}"
            : !tensorRtGpuReady
                ? $"{device.Name} 的计算能力为 SM {capability}；当前 TensorRT 10.9 要求至少 SM 7.5。CUDA 推理仍可安装和使用。"
                : $"{device.Name}（SM {capability}）和 NVIDIA 驱动满足当前 TensorRT 10.9 的预检要求。";
        return new(cudaSupported, tensorRtSupported, cudaDetail, tensorRtDetail);
    }

    private static bool AtLeast(NvidiaGpuInfo device, int major, int minor) =>
        device.ComputeCapabilityMajor > major ||
        device.ComputeCapabilityMajor == major && device.ComputeCapabilityMinor >= minor;

    private static string FormatCudaVersion(int? version) =>
        version is { } value && value > 0 ? $"{value / 1000}.{value % 1000 / 10}" : "未知";
}
