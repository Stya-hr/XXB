using System.IO;

namespace XXB.Desktop.Session;

internal enum YoloModelKind { Fish, WhiteLine, Coastline }

internal sealed class YoloModelCatalog(string assetsDirectory)
{
    internal const string FishDefault = "fish_n_640.onnx";
    internal const string LakeFishDefault = "fish_n_640.onnx";
    internal const string WhiteLineDefault = "baixian_n_960.onnx";
    internal const string CoastlineDefault = "haiyang_n_960.onnx";
    public static YoloModelCatalog Application { get; } = new(Path.Combine(AppContext.BaseDirectory, "assets"));

    public string[] List(YoloModelKind kind)
    {
        var directory = Path.Combine(assetsDirectory, Folder(kind));
        try
        {
            return Directory.EnumerateFiles(directory)
                .Where(path => string.Equals(Path.GetExtension(path), ".onnx", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    public static string? Resolve(YoloModelKind kind, string? configured, IReadOnlyList<string> installed)
    {
        if (installed.Count == 0)
            return null;

        var name = string.IsNullOrEmpty(configured) ? null : Path.GetFileName(configured);
        if (name is not null)
        {
            if (Find(installed, name) is { } exact)
                return exact;
            if (Replacement(kind, name) is { } replacement && Find(installed, replacement) is { } renamed)
                return renamed;
        }

        // 没有配置或配置的文件已不存在时，统一使用目录中排序最靠前的模型。
        return First(installed);
    }

    public string Migrate(YoloModelKind kind, string? configured)
    {
        if (string.IsNullOrEmpty(configured))
            return configured ?? "";

        var name = Path.GetFileName(configured);
        var installed = List(kind);
        if (installed.Length == 0)
            return name;
        if (Find(installed, name) is { } exact)
            return exact;
        return Resolve(kind, name, installed) ?? name;
    }

    private static string First(IReadOnlyList<string> installed)
    {
        var first = installed[0];
        for (var index = 1; index < installed.Count; index++)
        {
            if (string.Compare(installed[index], first, StringComparison.OrdinalIgnoreCase) < 0)
                first = installed[index];
        }
        return first;
    }

    public string RequirePath(YoloModelKind kind, string? configured)
    {
        var folder = Folder(kind);
        if (Resolve(kind, configured, List(kind)) is { } model)
            return Path.Combine(assetsDirectory, folder, model);
        var detail = string.IsNullOrEmpty(configured) ? "" : $"「{configured}」";
        throw new FileNotFoundException($"未找到 YOLO 模型{detail}，请在钓鱼设置中选择 assets/{folder} 目录中的可用模型。");
    }

    private static string? Find(IReadOnlyList<string> installed, string? name) =>
        installed.FirstOrDefault(file => string.Equals(file, name, StringComparison.OrdinalIgnoreCase));

    private static string? Replacement(YoloModelKind kind, string model) => (kind, model.ToLowerInvariant()) switch
    {
        (YoloModelKind.Fish, "best.onnx") => FishDefault,
        (YoloModelKind.Fish, "best_640.onnx") => LakeFishDefault,
        (YoloModelKind.Fish, "fish-cpu.onnx") => "fish_n_640.onnx",
        (YoloModelKind.WhiteLine, "baixain.onnx") => WhiteLineDefault,
        (YoloModelKind.Coastline, "haiyang.onnx") => CoastlineDefault,
        _ => null
    };

    private static string Folder(YoloModelKind kind) => kind switch
    {
        YoloModelKind.Fish => "fish",
        YoloModelKind.WhiteLine => "baixian",
        YoloModelKind.Coastline => "haiyang",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
