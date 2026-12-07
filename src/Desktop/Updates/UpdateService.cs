using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XXB.Desktop.Updates;

internal sealed class UpdateService(string packageRoot, string updaterPath, Version currentVersion)
{
    private const string GitCodeApiRoot = "https://api.gitcode.com/api/v5/repos/MYWENT/XXB";
    private const string LatestReleaseUrl = GitCodeApiRoot + "/releases/latest?type=latest";
    private const long MaximumDownloadBytes = 4L * 1024 * 1024 * 1024;
    private static readonly HttpClient Client = CreateClient();
    private static readonly HttpClient ReleaseClient = CreateReleaseClient();
    private readonly string updateDirectory = Path.Combine(packageRoot, ".xxb-update");

    public string CurrentVersion { get; } = FormatVersion(currentVersion);

    public static UpdateService? CreateForPortableInstall()
    {
        var appDirectory = Path.GetFullPath(AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var appInfo = new DirectoryInfo(appDirectory);
        if (!appInfo.Name.Equals("app", StringComparison.OrdinalIgnoreCase) ||
            appInfo.Parent is not { } packageRoot ||
            !File.Exists(Path.Combine(appInfo.FullName, ".xxb-portable")))
            return null;

        var updaterPath = Path.Combine(packageRoot.FullName, "XXB.Updater.exe");
        var currentVersion = Assembly.GetEntryAssembly()?.GetName().Version;
        return currentVersion is not null && File.Exists(updaterPath)
            ? new UpdateService(packageRoot.FullName, updaterPath, currentVersion)
            : null;
    }

    public async Task<UpdateCheckResult> CheckAsync()
    {
        using var response = await ReleaseClient.GetAsync(LatestReleaseUrl, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > 1_048_576)
            throw new InvalidDataException("GitCode 发行信息超过允许大小。");

        await using var releaseStream = await response.Content.ReadAsStreamAsync();
        var release = await JsonSerializer.DeserializeAsync<GitCodeRelease>(releaseStream)
            ?? throw new InvalidDataException("GitCode 最新发行信息为空。");
        if (!string.Equals(release.ReleaseStatus, "latest", StringComparison.OrdinalIgnoreCase) ||
            !TryParseReleaseTag(release.TagName, out var releaseVersion))
            throw new InvalidDataException("GitCode 最新发行信息中的状态或版本号无效。");
        if (releaseVersion <= ParseVersion(CurrentVersion))
            return new UpdateCheckResult(CurrentVersion, null, null);

        var manifestAssets = (release.Assets ?? [])
            .Where(asset => asset.Name.Equals("XXB-update.json", StringComparison.Ordinal))
            .ToArray();
        if (manifestAssets.Length != 1)
            throw new InvalidDataException("GitCode 最新发行缺少唯一的 XXB-update.json 附件。");

        var manifestUrl = GetAssetDownloadUrl(releaseVersion, manifestAssets[0].Name);
        using var manifestResponse = await Client.GetAsync(manifestUrl, HttpCompletionOption.ResponseHeadersRead);
        manifestResponse.EnsureSuccessStatusCode();
        if (manifestResponse.Content.Headers.ContentLength is > 1_048_576)
            throw new InvalidDataException("更新清单超过允许大小。");

        await using var manifestStream = await manifestResponse.Content.ReadAsStreamAsync();
        var manifest = await JsonSerializer.DeserializeAsync<UpdateManifest>(manifestStream)
            ?? throw new InvalidDataException("更新清单为空。");
        if (manifest.SchemaVersion != 1 ||
            manifest.Full is null ||
            manifest.Patches is null ||
            !TryParseVersion(manifest.Version, out var manifestVersion) ||
            manifestVersion != releaseVersion)
            throw new InvalidDataException("更新清单格式或版本号无效。");

        var full = ValidateAsset(manifest.Full, releaseVersion);
        var matchingPatches = manifest.Patches
            .Where(patch => TryParseVersion(patch.FromVersion, out var fromVersion) &&
                            fromVersion == ParseVersion(CurrentVersion))
            .ToArray();
        if (matchingPatches.Length > 1)
            throw new InvalidDataException("更新清单包含重复的当前版本增量包。");

        var delta = matchingPatches.Length == 1
            ? ValidateAsset(matchingPatches[0].Asset, releaseVersion)
            : null;
        var releaseNotes = GetReleaseNotes(release, releaseVersion);
        return new UpdateCheckResult(FormatVersion(releaseVersion),
            new AvailableUpdate(FormatVersion(releaseVersion), full, delta), releaseNotes);
    }

    public async Task<DownloadedUpdate> DownloadAsync(
        AvailableUpdate update,
        IProgress<UpdateDownloadProgress>? progress = null)
    {
        Exception? deltaFailure = null;
        if (update.Delta is { } delta)
        {
            try
            {
                var deltaPath = await DownloadAssetAsync(delta, progress);
                return new DownloadedUpdate(deltaPath, delta.Sha256, update.Version, true, null);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                deltaFailure = error;
            }
        }

        var fullPath = await DownloadAssetAsync(update.Full, progress);
        return new DownloadedUpdate(fullPath, update.Full.Sha256, update.Version, false,
            deltaFailure is null ? null : "增量包校验或下载失败，已改用完整包。");
    }

    public void StartUpdater(DownloadedUpdate update)
    {
        var packagePath = Path.GetFullPath(update.PackagePath);
        if (!packagePath.StartsWith(Path.GetFullPath(updateDirectory) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("更新包不在便携目录的更新暂存区中。");

        var startInfo = new ProcessStartInfo
        {
            FileName = updaterPath,
            WorkingDirectory = packageRoot,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        AddArgument(startInfo, "--root", packageRoot);
        AddArgument(startInfo, "--package", packagePath);
        AddArgument(startInfo, "--sha256", update.Sha256);
        AddArgument(startInfo, "--wait-pid", Environment.ProcessId.ToString());
        AddArgument(startInfo, "--current-version", CurrentVersion);
        AddArgument(startInfo, "--target-version", update.Version);
        var updaterProcess = Process.Start(startInfo);
        if (updaterProcess is null)
            throw new InvalidOperationException("无法启动 XXB 更新器。");
        updaterProcess.Dispose();
    }

    private async Task<string> DownloadAssetAsync(
        UpdateAsset asset,
        IProgress<UpdateDownloadProgress>? progress)
    {
        Directory.CreateDirectory(updateDirectory);
        var destination = Path.Combine(updateDirectory, $"{Guid.NewGuid():N}.zip");
        try
        {
            using var response = await Client.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaximumDownloadBytes)
                throw new InvalidDataException("更新包超过允许大小。");

            await using var input = await response.Content.ReadAsStreamAsync();
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                131_072, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131_072];
            long total = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer);
                if (read == 0)
                    break;
                total += read;
                if (total > MaximumDownloadBytes)
                    throw new InvalidDataException("更新包超过允许大小。");

                await output.WriteAsync(buffer.AsMemory(0, read));
                hash.AppendData(buffer, 0, read);
                progress?.Report(new UpdateDownloadProgress(asset.Name, total,
                    response.Content.Headers.ContentLength ?? asset.SizeBytes));
            }

            await output.FlushAsync();
            if (asset.SizeBytes > 0 && total != asset.SizeBytes)
                throw new InvalidDataException("更新包大小与清单不一致。");

            var actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualHash), Convert.FromHexString(asset.Sha256)))
                throw new InvalidDataException("更新包 SHA-256 校验失败。");

            return destination;
        }
        catch
        {
            File.Delete(destination);
            throw;
        }
    }

    private static UpdateAsset ValidateAsset(UpdateAsset asset, Version releaseVersion)
    {
        var expectedUrl = new Uri(GetAssetDownloadUrl(releaseVersion, asset.Name));
        if (string.IsNullOrWhiteSpace(asset.Name) ||
            !Path.GetFileName(asset.Name).Equals(asset.Name, StringComparison.Ordinal) ||
            !Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Authority.Equals(expectedUrl.Authority, StringComparison.OrdinalIgnoreCase) ||
            uri.UserInfo.Length > 0 ||
            !uri.AbsolutePath.Equals(expectedUrl.AbsolutePath, StringComparison.Ordinal) ||
            uri.Query.Length > 0 ||
            uri.Fragment.Length > 0 ||
            asset.Sha256.Length != 64 ||
            asset.Sha256.Any(character => !Uri.IsHexDigit(character)) ||
            asset.SizeBytes is < 0 or > MaximumDownloadBytes)
            throw new InvalidDataException("更新清单中的下载资源无效。");

        return asset;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("XXB", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        return client;
    }

    private static HttpClient CreateReleaseClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("XXB", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    private static string GetAssetDownloadUrl(Version version, string name)
    {
        var tag = Uri.EscapeDataString($"v{FormatVersion(version)}");
        var fileName = Uri.EscapeDataString(name);
        return $"{GitCodeApiRoot}/releases/{tag}/attach_files/{fileName}/download";
    }

    private static string? GetReleaseNotes(GitCodeRelease release, Version expectedVersion)
    {
        if (!TryParseReleaseTag(release.TagName, out var releaseVersion) ||
            releaseVersion != expectedVersion ||
            string.IsNullOrWhiteSpace(release.Body))
            return null;

        var notes = release.Body.Trim();
        return notes.Length <= 12_000 ? notes : notes[..12_000];
    }

    private static void AddArgument(ProcessStartInfo startInfo, string name, string value)
    {
        startInfo.ArgumentList.Add(name);
        startInfo.ArgumentList.Add(value);
    }

    private static bool TryParseVersion(string? value, out Version version)
    {
        if (Version.TryParse(value, out var parsed) && parsed.Build >= 0)
        {
            version = new Version(parsed.Major, parsed.Minor, parsed.Build);
            return true;
        }

        version = new Version(0, 0, 0);
        return false;
    }

    private static bool TryParseReleaseTag(string? value, out Version version)
    {
        if (value is { Length: > 1 } &&
            (value[0] == 'v' || value[0] == 'V') &&
            TryParseVersion(value[1..], out version))
            return true;

        version = new Version(0, 0, 0);
        return false;
    }

    private static Version ParseVersion(string value) =>
        Version.TryParse(value, out var version) && version.Build >= 0
            ? new Version(version.Major, version.Minor, version.Build)
            : throw new InvalidDataException("版本号无效。");

    private static string FormatVersion(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";

    private sealed class UpdateManifest
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; init; }

        [JsonPropertyName("version")]
        public string? Version { get; init; }

        [JsonPropertyName("full")]
        public UpdateAsset Full { get; init; } = new();

        [JsonPropertyName("patches")]
        public List<UpdatePatch> Patches { get; init; } = [];
    }

    private sealed class GitCodeRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; init; }

        [JsonPropertyName("body")]
        public string? Body { get; init; }

        [JsonPropertyName("release_status")]
        public string? ReleaseStatus { get; init; }

        [JsonPropertyName("assets")]
        public List<GitCodeReleaseAsset>? Assets { get; init; } = [];
    }

    private sealed class GitCodeReleaseAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = "";
    }

    private sealed class UpdatePatch
    {
        [JsonPropertyName("fromVersion")]
        public string? FromVersion { get; init; }

        [JsonPropertyName("asset")]
        public UpdateAsset Asset { get; init; } = new();
    }

    internal sealed class UpdateAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = "";

        [JsonPropertyName("url")]
        public string Url { get; init; } = "";

        [JsonPropertyName("sha256")]
        public string Sha256 { get; init; } = "";

        [JsonPropertyName("sizeBytes")]
        public long SizeBytes { get; init; }
    }

    internal sealed record UpdateCheckResult(string CurrentVersion, AvailableUpdate? Update, string? ReleaseNotes);

    internal sealed record AvailableUpdate(string Version, UpdateAsset Full, UpdateAsset? Delta);

    internal sealed record DownloadedUpdate(
        string PackagePath,
        string Sha256,
        string Version,
        bool IsDelta,
        string? FallbackMessage);

    internal sealed record UpdateDownloadProgress(string AssetName, long BytesDownloaded, long? TotalBytes);
}
