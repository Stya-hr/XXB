using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace XXB.Windows.Inference;

internal sealed record NvidiaRuntimePackage(string Id, string Name, string DownloadUrl, string Sha256, string[] Libraries);
internal sealed record NvidiaRuntimePackageReceipt(string Id, string ArchiveSha256, Dictionary<string, long> FileSizes);

internal static class NvidiaRuntimePackages
{
    private const string ReceiptName = ".xxb-package.json";
    private const string Cuda = "https://developer.download.nvidia.com/compute/cuda/redist/";
    private const string Cudnn = "https://developer.download.nvidia.com/compute/cudnn/redist/";

    internal static readonly NvidiaRuntimePackage[] All =
    [
        new("cuda-runtime", "CUDA 运行库", Cuda + "cuda_cudart/windows-x86_64/cuda_cudart-windows-x86_64-12.8.90-archive.zip",
            "4A39058FD8519444A81CFC7AE055D136F48D1A31FFA41AE255B35B2EDD61E13B", ["cudart64_12.dll"]),
        new("cublas", "cuBLAS", Cuda + "libcublas/windows-x86_64/libcublas-windows-x86_64-12.8.4.1-archive.zip",
            "57A470112CEC7E112C95253DDE8B3C7184D795DBD92B0BDE77A4CB7F8C94C8AA", ["cublas64_12.dll", "cublasLt64_12.dll"]),
        new("cufft", "cuFFT", Cuda + "libcufft/windows-x86_64/libcufft-windows-x86_64-11.3.3.83-archive.zip",
            "CC6E0BA958CF23387B462017A24464C72BD901549046133F3D1EBCC3D7444C90", ["cufft64_11.dll"]),
        new("curand", "cuRAND", Cuda + "libcurand/windows-x86_64/libcurand-windows-x86_64-10.3.9.90-archive.zip",
            "46EBA36C20748B21A5927B569B943337DD18485132119DFB39A5BCDA4EDB12E2", ["curand64_10.dll"]),
        new("nvrtc", "NVRTC", Cuda + "cuda_nvrtc/windows-x86_64/cuda_nvrtc-windows-x86_64-12.8.93-archive.zip",
            "A63302A077F0248A743A1A7CAA7DBD80D0FAC56C6CFA9C41FA05FAC9B7E5EDA5", ["nvrtc64_120_0.dll"]),
        new("cudnn", "cuDNN 9", Cudnn + "cudnn/windows-x86_64/cudnn-windows-x86_64-9.10.2.21_cuda12-archive.zip",
            "C1A4567D822EBDA7373FA1F19255DFF4942302DE741F830160B6C7D1FB31AF23", ["cudnn64_9.dll", "cudnn_graph64_9.dll"]),
        new("tensorrt", "TensorRT 10", "https://developer.nvidia.com/downloads/compute/machine-learning/tensorrt/10.9.0/zip/TensorRT-10.9.0.34.Windows.win10.cuda-12.8.zip",
            "C2758EB60191F01A47B24F54700E5463F577EBE129CD18FE835D0AA9F1E1A16D",
            ["nvinfer_10.dll", "nvinfer_plugin_10.dll", "nvinfer_builder_resource_10.dll", "nvonnxparser_10.dll"])
    ];

    internal static string NvidiaDirectory { get; } = GetNvidiaDirectory(AppContext.BaseDirectory);
    internal static string InstallDirectory { get; } = Path.Combine(NvidiaDirectory, "runtime");

    internal static string GetNvidiaDirectory(string applicationBaseDirectory)
    {
        var appBase = Path.GetFullPath(applicationBaseDirectory);
        var directory = new DirectoryInfo(appBase);
        if (directory.Name.Equals("app", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(appBase, ".xxb-portable")) &&
            directory.Parent is { } portableRoot)
            return Path.Combine(portableRoot.FullName, "nvidia");

        for (var current = directory; current is not null; current = current.Parent)
        {
            if (!File.Exists(Path.Combine(current.FullName, "XXB.slnx")))
                continue;
            var projectNvidiaDirectory = Path.Combine(current.FullName, "nvidia");
            if (Directory.Exists(projectNvidiaDirectory))
                return projectNvidiaDirectory;
            break;
        }

        return Path.Combine(appBase, "nvidia");
    }

    internal static NvidiaRuntimePackage[] ForTensorRt(bool includeTensorRt) =>
        All.Where(package => includeTensorRt || package.Id is not ("tensorrt" or "nvrtc")).ToArray();

    internal static bool IsInstalled(NvidiaRuntimePackage package, string? installDirectory = null)
    {
        var destination = Path.Combine(installDirectory ?? InstallDirectory, package.Id);
        var receiptPath = Path.Combine(destination, ReceiptName);
        if (!File.Exists(receiptPath))
            return false;
        try
        {
            var receipt = JsonSerializer.Deserialize<NvidiaRuntimePackageReceipt>(File.ReadAllText(receiptPath));
            if (receipt is null || receipt.FileSizes is null || receipt.Id != package.Id ||
                !string.Equals(receipt.ArchiveSha256, package.Sha256, StringComparison.OrdinalIgnoreCase))
                return false;
            return receipt.FileSizes.Count > 0 && receipt.FileSizes.All(pair =>
                File.Exists(Path.Combine(destination, pair.Key)) &&
                new FileInfo(Path.Combine(destination, pair.Key)).Length == pair.Value) &&
                package.Libraries.All(library => receipt.FileSizes.ContainsKey(library));
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static string Import(string archivePath, CancellationToken ct, string? installDirectory = null)
    {
        using var input = File.OpenRead(archivePath);
        var hash = Convert.ToHexString(SHA256.HashDataAsync(input, ct).AsTask().GetAwaiter().GetResult());
        var package = All.FirstOrDefault(item => item.Sha256 == hash)
            ?? throw new InvalidDataException("此 ZIP 与支持的官方归档不匹配，请使用检查结果里的下载按钮获取对应版本。");
        input.Position = 0;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        installDirectory ??= InstallDirectory;
        Directory.CreateDirectory(installDirectory);
        var destination = Path.Combine(installDirectory, package.Id);
        var staging = Path.Combine(installDirectory, $".{package.Id}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var entry in archive.Entries.Where(IsRuntimeFile))
            {
                ct.ThrowIfCancellationRequested();
                using var source = entry.Open();
                using var target = new FileStream(Path.Combine(staging, entry.Name), FileMode.CreateNew);
                source.CopyToAsync(target, ct).GetAwaiter().GetResult();
            }
            if (package.Libraries.Any(library => !File.Exists(Path.Combine(staging, library))))
                throw new InvalidDataException("官方归档中的运行库不完整。");
            var fileSizes = Directory.EnumerateFiles(staging, "*.dll", SearchOption.TopDirectoryOnly)
                .ToDictionary(path => Path.GetFileName(path)!, path => new FileInfo(path).Length, StringComparer.OrdinalIgnoreCase);
            var receipt = new NvidiaRuntimePackageReceipt(package.Id, package.Sha256, fileSizes);
            File.WriteAllText(Path.Combine(staging, ReceiptName), JsonSerializer.Serialize(receipt));
            ct.ThrowIfCancellationRequested();
            Install(staging, destination);
            return package.Name;
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }

    private static void Install(string staging, string destination)
    {
        using var importLock = new FileStream(destination + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var backup = staging + ".previous";
        if (Directory.Exists(destination))
            Directory.Move(destination, backup);
        try
        {
            Directory.Move(staging, destination);
        }
        catch
        {
            if (Directory.Exists(backup))
                Directory.Move(backup, destination);
            throw;
        }
        if (Directory.Exists(backup))
        {
            try { Directory.Delete(backup, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsRuntimeFile(ZipArchiveEntry entry)
    {
        var parent = Path.GetFileName(Path.GetDirectoryName(entry.FullName));
        return (parent is "bin" or "lib") && entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
    }
}
