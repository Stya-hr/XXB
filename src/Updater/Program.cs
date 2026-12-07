using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace XXB.Updater;

internal static class Program
{
    private const long MaximumArchiveBytes = 4L * 1024 * 1024 * 1024;
    private const string PortableMarker = ".xxb-portable";

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Apply(ParseArguments(args));
            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show($"更新未完成，旧版本已尽可能恢复。\n\n{error.Message}",
                "XXB 更新失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static void Apply(Arguments arguments)
    {
        var root = Path.GetFullPath(arguments.Root);
        var appDirectory = Path.Combine(root, "app");
        var updaterPath = Path.GetFullPath(Environment.ProcessPath
            ?? throw new InvalidOperationException("无法确定更新器路径。"));
        var expectedUpdaterPath = Path.Combine(root, "XXB.Updater.exe");
        var packagePath = Path.GetFullPath(arguments.Package);
        var workDirectory = Path.Combine(root, ".xxb-update");

        if (!updaterPath.Equals(expectedUpdaterPath, StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(appDirectory) ||
            !File.Exists(Path.Combine(appDirectory, PortableMarker)) ||
            !packagePath.StartsWith(Path.GetFullPath(workDirectory) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(root, "XXB.exe")))
            throw new InvalidOperationException("更新器只支持完整解压的 XXB 便携版目录。");

        ValidateHashText(arguments.Sha256);
        ValidateVersion(arguments.CurrentVersion);
        ValidateVersion(arguments.TargetVersion);
        WaitForApplication(arguments.WaitPid, appDirectory);
        VerifyArchiveHash(packagePath, arguments.Sha256);

        var currentVersion = ReadApplicationVersion(appDirectory);
        if (!currentVersion.Equals(arguments.CurrentVersion, StringComparison.Ordinal))
            throw new InvalidDataException($"当前程序版本为 {currentVersion}，与更新请求中的 {arguments.CurrentVersion} 不一致。");

        Directory.CreateDirectory(workDirectory);
        var stageDirectory = Path.Combine(workDirectory, $"stage-{Guid.NewGuid():N}");
        var backupDirectory = Path.Combine(workDirectory, $"backup-{Guid.NewGuid():N}");
        var failedDirectory = Path.Combine(workDirectory, $"failed-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stageDirectory);

        try
        {
            using (var archive = ZipFile.OpenRead(packagePath))
            {
                var archivePrefix = FindArchivePrefix(archive);
                var entries = IndexArchive(archive, archivePrefix);
                if (entries.TryGetValue("XXB-patch.json", out var patchEntry))
                    ApplyPatch(archive, entries, patchEntry, appDirectory, stageDirectory, arguments);
                else
                    ExtractFullPackage(archive, archivePrefix, stageDirectory);
            }

            PreserveNvidiaRuntime(appDirectory, stageDirectory);
            ValidateStagedApplication(stageDirectory, arguments.TargetVersion);
            SwapAndRestart(root, appDirectory, stageDirectory, backupDirectory, failedDirectory);
            TryDeleteDirectory(workDirectory);
        }
        finally
        {
            TryDeleteDirectory(stageDirectory);
        }
    }

    private static Arguments ParseArguments(string[] args)
    {
        if (args.Length != 12)
            throw new ArgumentException("更新器启动参数无效。");

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index += 2)
        {
            if (!args[index].StartsWith("--", StringComparison.Ordinal) ||
                !values.TryAdd(args[index], args[index + 1]))
                throw new ArgumentException("更新器启动参数无效。");
        }

        return new Arguments(
            Required(values, "--root"),
            Required(values, "--package"),
            Required(values, "--sha256"),
            int.TryParse(Required(values, "--wait-pid"), out var pid) && pid > 0
                ? pid
                : throw new ArgumentException("应用进程号无效。"),
            Required(values, "--current-version"),
            Required(values, "--target-version"));
    }

    private static string Required(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException($"缺少更新参数 {key}。");

    private static void WaitForApplication(int processId, string appDirectory)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var executablePath = process.MainModule?.FileName;
            if (executablePath is null ||
                !Path.GetFullPath(executablePath).Equals(
                    Path.GetFullPath(Path.Combine(appDirectory, "XXB.exe")),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("等待退出的进程不是当前 XXB 实例。");

            process.WaitForExit();
        }
        catch (ArgumentException)
        {
            // The app may finish shutting down before the updater gets scheduled.
        }
    }

    private static void VerifyArchiveHash(string packagePath, string expectedHash)
    {
        using var stream = File.OpenRead(packagePath);
        var actualHash = Convert.ToHexString(SHA256.HashData(stream));
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actualHash), Convert.FromHexString(expectedHash)))
            throw new InvalidDataException("下载包 SHA-256 校验失败。");
    }

    private static string FindArchivePrefix(ZipArchive archive) =>
        archive.Entries.Any(entry =>
            entry.FullName.Equals("XXB/app/XXB.exe", StringComparison.OrdinalIgnoreCase) ||
            entry.FullName.Equals("XXB/XXB-patch.json", StringComparison.OrdinalIgnoreCase))
            ? "XXB/"
            : "";

    private static Dictionary<string, ZipArchiveEntry> IndexArchive(ZipArchive archive, string archivePrefix)
    {
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            ValidateArchivePath(entry.FullName);
            var key = NormalizeArchivePath(entry.FullName, archivePrefix);
            if (key.Length == 0 && entry.Name.Length == 0)
                continue;
            if (key.Length == 0 || !entries.TryAdd(key, entry))
                throw new InvalidDataException($"更新包包含重复或空路径：{entry.FullName}");

            if (entry.Name.Length > 0)
            {
                expandedBytes = checked(expandedBytes + entry.Length);
                if (expandedBytes > MaximumArchiveBytes)
                    throw new InvalidDataException("更新包解压后超过允许大小。");
            }
        }

        return entries;
    }

    private static void ExtractFullPackage(
        ZipArchive archive,
        string archivePrefix,
        string stageDirectory)
    {
        var foundExecutable = false;
        foreach (var entry in archive.Entries)
        {
            var name = NormalizeArchivePath(entry.FullName, archivePrefix);
            if (name.Length == 0 || entry.Name.Length == 0 ||
                !name.StartsWith("app/", StringComparison.OrdinalIgnoreCase))
                continue;

            var relativePath = name["app/".Length..];
            if (relativePath.Length == 0 || IsNvidiaPath(relativePath))
                continue;

            var destination = ResolveSafePath(stageDirectory, relativePath);
            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = entry.Open();
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            if (relativePath.Equals("XXB.exe", StringComparison.OrdinalIgnoreCase))
                foundExecutable = true;
        }

        if (!foundExecutable)
            throw new InvalidDataException("全量包中缺少 app/XXB.exe。");
    }

    private static void ApplyPatch(
        ZipArchive archive,
        IReadOnlyDictionary<string, ZipArchiveEntry> entries,
        ZipArchiveEntry patchEntry,
        string appDirectory,
        string stageDirectory,
        Arguments arguments)
    {
        if (patchEntry.Length > 4 * 1024 * 1024)
            throw new InvalidDataException("增量包清单超过允许大小。");

        PatchManifest manifest;
        using (var stream = patchEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<PatchManifest>(stream)
                ?? throw new InvalidDataException("增量包清单为空。");
        }

        if (manifest.SchemaVersion != 1 ||
            !manifest.FromVersion.Equals(arguments.CurrentVersion, StringComparison.Ordinal) ||
            !manifest.Version.Equals(arguments.TargetVersion, StringComparison.Ordinal))
            throw new InvalidDataException("增量包不适用于当前程序版本。");

        CopyDirectory(appDirectory, stageDirectory, excludeNvidia: true);
        var fileEntries = new Dictionary<string, PatchFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            ValidateRelativePath(file.Path);
            ValidateHashText(file.Sha256);
            if (IsNvidiaPath(file.Path) || !fileEntries.TryAdd(file.Path, file))
                throw new InvalidDataException($"增量包包含无效或重复文件：{file.Path}");
        }

        var deletions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in manifest.Deleted)
        {
            ValidateRelativePath(path);
            if (IsNvidiaPath(path) ||
                path.Equals(PortableMarker, StringComparison.OrdinalIgnoreCase) ||
                !deletions.Add(path))
                throw new InvalidDataException($"增量包包含无效或重复删除路径：{path}");
        }

        if (fileEntries.Keys.Any(deletions.Contains))
            throw new InvalidDataException("增量包同时修改并删除了同一文件。");

        var deletedEntry = entries.TryGetValue("DELETED.txt", out var listedDeletes)
            ? listedDeletes
            : throw new InvalidDataException("增量包缺少 DELETED.txt。");
        using (var reader = new StreamReader(deletedEntry.Open(), Encoding.UTF8))
        {
            var listed = reader.ReadToEnd()
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.StartsWith("app/", StringComparison.OrdinalIgnoreCase)
                    ? line["app/".Length..]
                    : throw new InvalidDataException("DELETED.txt 中存在无效路径。"))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!listed.SetEquals(deletions))
                throw new InvalidDataException("DELETED.txt 与增量清单不一致。");
        }

        var expectedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "XXB-patch.json",
            "DELETED.txt"
        };
        foreach (var pair in fileEntries)
        {
            var archiveName = $"app/{pair.Key}";
            expectedEntries.Add(archiveName);
            if (!entries.TryGetValue(archiveName, out var entry))
                throw new InvalidDataException($"增量包缺少文件：{pair.Key}");

            var destination = ResolveSafePath(stageDirectory, pair.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using (var input = entry.Open())
            using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                input.CopyTo(output);

            if (!HashFile(destination).Equals(pair.Value.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"增量文件 SHA-256 校验失败：{pair.Key}");
        }

        foreach (var path in deletions)
            File.Delete(ResolveSafePath(stageDirectory, path));

        var actualFiles = entries
            .Where(pair => pair.Value.Name.Length > 0)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!actualFiles.SetEquals(expectedEntries))
            throw new InvalidDataException("增量包包含未列出的文件。");
    }

    private static void PreserveNvidiaRuntime(string appDirectory, string stageDirectory)
    {
        var source = Path.Combine(appDirectory, "nvidia");
        if (Directory.Exists(source))
            CopyDirectory(source, Path.Combine(stageDirectory, "nvidia"), excludeNvidia: false);
    }

    private static void ValidateStagedApplication(string stageDirectory, string targetVersion)
    {
        if (!File.Exists(Path.Combine(stageDirectory, "XXB.exe")) ||
            !File.Exists(Path.Combine(stageDirectory, PortableMarker)))
            throw new InvalidDataException("更新后的程序缺少可执行文件或便携版标记。");

        var stagedVersion = ReadApplicationVersion(stageDirectory);
        if (!stagedVersion.Equals(targetVersion, StringComparison.Ordinal))
            throw new InvalidDataException($"更新包中的程序版本为 {stagedVersion}，预期为 {targetVersion}。");
    }

    private static string ReadApplicationVersion(string appDirectory)
    {
        var assemblyPath = Path.Combine(appDirectory, "XXB.dll");
        if (!File.Exists(assemblyPath))
            throw new InvalidDataException("应用目录缺少 XXB.dll。");

        var version = AssemblyName.GetAssemblyName(assemblyPath).Version
            ?? throw new InvalidDataException("无法读取应用版本。");
        return $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
    }

    private static void SwapAndRestart(
        string root,
        string appDirectory,
        string stageDirectory,
        string backupDirectory,
        string failedDirectory)
    {
        Directory.Move(appDirectory, backupDirectory);
        try
        {
            Directory.Move(stageDirectory, appDirectory);
            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(root, "XXB.exe"),
                WorkingDirectory = root,
                UseShellExecute = false
            };
            var updatedProcess = Process.Start(startInfo);
            if (updatedProcess is null)
                throw new InvalidOperationException("无法重新启动 XXB。");
            updatedProcess.Dispose();
        }
        catch
        {
            if (Directory.Exists(appDirectory))
                Directory.Move(appDirectory, failedDirectory);
            if (Directory.Exists(backupDirectory))
                Directory.Move(backupDirectory, appDirectory);

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(root, "XXB.exe"),
                    WorkingDirectory = root,
                    UseShellExecute = false
                })?.Dispose();
            }
            catch
            {
                // Keep the restored app directory for manual launch.
            }

            TryDeleteDirectory(failedDirectory);
            throw;
        }

        TryDeleteDirectory(backupDirectory);
    }

    private static void CopyDirectory(string source, string destination, bool excludeNvidia)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var name = Path.GetFileName(entry);
            if (excludeNvidia && name.Equals("nvidia", StringComparison.OrdinalIgnoreCase))
                continue;

            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"不支持更新目录中的符号链接：{entry}");

            var target = Path.Combine(destination, name);
            if ((attributes & FileAttributes.Directory) != 0)
                CopyDirectory(entry, target, excludeNvidia: false);
            else
                File.Copy(entry, target, overwrite: false);
        }
    }

    private static string ResolveSafePath(string root, string relativePath)
    {
        ValidateRelativePath(relativePath);
        var destination = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!destination.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包路径越过应用目录。");
        return destination;
    }

    private static string NormalizeArchivePath(string path, string archivePrefix)
    {
        if (archivePrefix.Length > 0)
        {
            if (!path.StartsWith(archivePrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"更新包路径不在预期目录中：{path}");
            path = path[archivePrefix.Length..];
        }

        return path.TrimEnd('/');
    }

    private static void ValidateArchivePath(string path)
    {
        if (path.Contains('\\') || path.Contains(':'))
            throw new InvalidDataException($"更新包包含无效路径：{path}");

        var trimmed = path.TrimEnd('/');
        if (trimmed.Length == 0)
            throw new InvalidDataException("更新包包含空路径。");
        ValidateRelativePath(trimmed);
    }

    private static void ValidateRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            path.StartsWith("/", StringComparison.Ordinal) ||
            path.Contains('\\') ||
            path.Contains(':') ||
            path.Split('/').Any(segment => segment.Length == 0 || segment is "." or ".."))
            throw new InvalidDataException($"更新包包含无效路径：{path}");
    }

    private static bool IsNvidiaPath(string path) =>
        path.Equals("nvidia", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("nvidia/", StringComparison.OrdinalIgnoreCase);

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void ValidateHashText(string value)
    {
        if (value.Length != 64 || value.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException("更新包 SHA-256 格式无效。");
    }

    private static void ValidateVersion(string value)
    {
        if (!Version.TryParse(value, out var version) || version.Build < 0 ||
            value != $"{version.Major}.{version.Minor}.{version.Build}")
            throw new InvalidDataException("更新版本号无效。");
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // A leftover staging or backup directory is recoverable and must not hide the update result.
        }
    }

    private sealed record Arguments(
        string Root,
        string Package,
        string Sha256,
        int WaitPid,
        string CurrentVersion,
        string TargetVersion);

    private sealed class PatchManifest
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; init; }

        [JsonPropertyName("fromVersion")]
        public string FromVersion { get; init; } = "";

        [JsonPropertyName("version")]
        public string Version { get; init; } = "";

        [JsonPropertyName("files")]
        public List<PatchFile> Files { get; init; } = [];

        [JsonPropertyName("deleted")]
        public List<string> Deleted { get; init; } = [];
    }

    private sealed class PatchFile
    {
        [JsonPropertyName("path")]
        public string Path { get; init; } = "";

        [JsonPropertyName("sha256")]
        public string Sha256 { get; init; } = "";
    }
}
