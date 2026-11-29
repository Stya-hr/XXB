using System.Windows;
using System.Windows.Media;

namespace XXB.Desktop.Themes;

internal sealed record AccentThemeChoice(
    string Key,
    string Name,
    Color Accent,
    Color HoverAccent,
    Color PressedAccent,
    Color Soft,
    Color SoftHover,
    Color DarkAccent,
    Color DarkHoverAccent,
    Color DarkPressedAccent,
    Color DarkSoft,
    Color DarkSoftHover)
{
    public Brush Swatch => new SolidColorBrush(Accent);
}

internal static class AccentThemeManager
{
    public const string DefaultKey = "rose";
    private static string activeKey = DefaultKey;

    public static IReadOnlyList<AccentThemeChoice> Choices { get; } =
    [
        new("rose", "品牌粉", Color.FromRgb(198, 37, 80), Color.FromRgb(173, 31, 70),
            Color.FromRgb(149, 25, 56), Color.FromRgb(252, 236, 241), Color.FromRgb(247, 220, 230),
            Color.FromRgb(240, 138, 161), Color.FromRgb(245, 165, 183), Color.FromRgb(217, 103, 131),
            Color.FromRgb(71, 37, 48), Color.FromRgb(88, 48, 62)),
        new("ocean", "海蓝", Color.FromRgb(37, 99, 235), Color.FromRgb(29, 78, 216),
            Color.FromRgb(30, 64, 175), Color.FromRgb(239, 246, 255), Color.FromRgb(219, 234, 254),
            Color.FromRgb(126, 169, 255), Color.FromRgb(155, 190, 255), Color.FromRgb(90, 141, 242),
            Color.FromRgb(38, 59, 94), Color.FromRgb(48, 75, 119)),
        new("teal", "青绿", Color.FromRgb(15, 118, 110), Color.FromRgb(17, 94, 89),
            Color.FromRgb(19, 78, 74), Color.FromRgb(240, 253, 250), Color.FromRgb(204, 251, 241),
            Color.FromRgb(95, 208, 193), Color.FromRgb(123, 224, 211), Color.FromRgb(64, 181, 168),
            Color.FromRgb(31, 64, 61), Color.FromRgb(39, 82, 77)),
        new("forest", "森林绿", Color.FromRgb(47, 107, 61), Color.FromRgb(37, 90, 50),
            Color.FromRgb(27, 69, 38), Color.FromRgb(241, 248, 241), Color.FromRgb(220, 238, 221),
            Color.FromRgb(138, 207, 146), Color.FromRgb(164, 220, 169), Color.FromRgb(112, 184, 118),
            Color.FromRgb(39, 63, 43), Color.FromRgb(51, 83, 56)),
        new("amber", "琥珀橙", Color.FromRgb(180, 83, 9), Color.FromRgb(146, 64, 14),
            Color.FromRgb(120, 53, 15), Color.FromRgb(255, 247, 237), Color.FromRgb(255, 237, 213),
            Color.FromRgb(255, 184, 107), Color.FromRgb(255, 202, 143), Color.FromRgb(232, 149, 62),
            Color.FromRgb(74, 53, 36), Color.FromRgb(92, 66, 44))
    ];

    private static readonly IReadOnlyDictionary<string, AccentThemeChoice> ByKey =
        Choices.ToDictionary(choice => choice.Key, StringComparer.Ordinal);

    public static string ActiveKey => activeKey;

    public static bool IsKnownKey(string? key) => key is not null && ByKey.ContainsKey(key);

    public static AccentThemeChoice Get(string? key) =>
        key is not null && ByKey.TryGetValue(key, out var choice) ? choice : ByKey[DefaultKey];

    public static void Apply(string? key)
    {
        activeKey = Get(key).Key;
        if (Application.Current is not { } application)
            return;

        var choice = Get(activeKey);
        var dark = ThemeManager.IsDark;
        application.Resources["Accent"] = new SolidColorBrush(dark ? choice.DarkAccent : choice.Accent);
        application.Resources["HoverAccent"] = new SolidColorBrush(dark ? choice.DarkHoverAccent : choice.HoverAccent);
        application.Resources["PressedAccent"] = new SolidColorBrush(dark ? choice.DarkPressedAccent : choice.PressedAccent);
        application.Resources["Soft"] = new SolidColorBrush(dark ? choice.DarkSoft : choice.Soft);
        application.Resources["SoftHover"] = new SolidColorBrush(dark ? choice.DarkSoftHover : choice.SoftHover);
    }
}
