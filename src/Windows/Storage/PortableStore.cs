using System.IO;
using System.Text.Json;

namespace XXB.Windows.Storage;

public sealed class PortableStore(string root)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string DataDirectory { get; } = Path.Combine(Path.GetFullPath(root), "data");
    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static PortableStore ForApplication(bool development = false) =>
        ForApplication(AppContext.BaseDirectory, development);

    internal static PortableStore ForApplication(string applicationBaseDirectory, bool development)
    {
        var appDirectory = new DirectoryInfo(Path.GetFullPath(applicationBaseDirectory));

        if (development)
        {
            var workspaceRoot = FindWorkspaceRoot(appDirectory)
                ?? throw new InvalidOperationException("Development mode must run from an XXB source checkout.");
            return new PortableStore(Path.Combine(workspaceRoot.FullName, "artifacts", "dev"));
        }

        if (appDirectory.Name.Equals("app", StringComparison.OrdinalIgnoreCase) &&
            appDirectory.Parent is { } packageRoot &&
            File.Exists(Path.Combine(appDirectory.FullName, ".xxb-portable")))
            return new PortableStore(packageRoot.FullName);

        var sourceRoot = FindWorkspaceRoot(appDirectory);
        return new PortableStore(sourceRoot?.FullName ?? appDirectory.FullName);
    }

    private static DirectoryInfo? FindWorkspaceRoot(DirectoryInfo appDirectory)
    {
        for (var directory = appDirectory; directory is not null; directory = directory.Parent)
        {
            if (directory.Name.Equals("publish", StringComparison.OrdinalIgnoreCase))
                break;
            if (directory.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                directory.Parent?.Name.Equals("Desktop", StringComparison.OrdinalIgnoreCase) == true &&
                directory.Parent.Parent?.Name.Equals("src", StringComparison.OrdinalIgnoreCase) == true &&
                directory.Parent.Parent.Parent is { } root &&
                File.Exists(Path.Combine(root.FullName, "XXB.slnx")))
                return root;
        }

        return null;
    }

    public T? Read<T>(string relativePath)
    {
        var path = GetPath(relativePath);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;
    }

    public void Write<T>(string relativePath, T value)
    {
        var path = PreparePath(relativePath);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public void AppendLog(string message) =>
        File.AppendAllText(PreparePath($"logs/{DateTime.Today:yyyy-MM-dd}.log"), message + Environment.NewLine);

    public (int Removed, IReadOnlyList<string> Failures) CleanupLogs(int retentionDays, DateTime? now = null)
    {
        if (retentionDays < 0)
            throw new ArgumentOutOfRangeException(nameof(retentionDays));

        string[] paths;
        try { paths = Directory.GetFiles(LogDirectory, "*.log", SearchOption.TopDirectoryOnly); }
        catch (DirectoryNotFoundException) { return (0, []); }

        var cutoff = retentionDays > 0 ? (now ?? DateTime.Now).AddDays(-retentionDays) : DateTime.MinValue;
        var removed = 0;
        List<string> failures = [];
        foreach (var path in paths)
        {
            try
            {
                if (retentionDays > 0 && File.GetLastWriteTime(path) >= cutoff)
                    continue;

                File.Delete(path);
                removed++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add(Path.GetFileName(path));
            }
        }

        return (removed, failures);
    }

    public string EnsureLogDirectory()
    {
        Directory.CreateDirectory(LogDirectory);
        return LogDirectory;
    }

    private string GetPath(string relativePath)
    {
        var fullPath = Path.GetFullPath(relativePath, DataDirectory);
        if (!fullPath.StartsWith(DataDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Runtime data path must be inside the data directory.", nameof(relativePath));
        return fullPath;
    }

    private string PreparePath(string relativePath)
    {
        var path = GetPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
}
