using Microsoft.Win32;
using System.Security;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace XXB.Desktop.Themes;

internal sealed record ThemeModeChoice(string Key, string Name);

internal static class ThemeManager
{
    public const string DefaultKey = "light";
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly IReadOnlyDictionary<string, Color> LightPalette = new Dictionary<string, Color>
    {
        ["Paper"] = Color.FromRgb(255, 255, 255),
        ["Rail"] = Color.FromRgb(243, 244, 247),
        ["HoverSurface"] = Color.FromRgb(233, 234, 240),
        ["Line"] = Color.FromRgb(230, 230, 236),
        ["Ink"] = Color.FromRgb(34, 35, 43),
        ["Muted"] = Color.FromRgb(91, 94, 107),
        ["InputSurface"] = Color.FromRgb(250, 250, 252),
        ["InputLine"] = Color.FromRgb(134, 138, 152),
        ["ScrollThumb"] = Color.FromRgb(175, 177, 187),
        ["DisabledSurface"] = Color.FromRgb(240, 240, 244),
        ["DisabledInk"] = Color.FromRgb(101, 105, 119),
        ["DisabledTabSurface"] = Color.FromRgb(218, 220, 228),
        ["DisabledTabInk"] = Color.FromRgb(85, 89, 102),
        ["Good"] = Color.FromRgb(23, 96, 68),
        ["GoodBackground"] = Color.FromRgb(231, 243, 237),
        ["Warn"] = Color.FromRgb(128, 80, 30),
        ["WarnBackground"] = Color.FromRgb(250, 240, 225),
        ["Error"] = Color.FromRgb(156, 41, 59),
        ["ErrorBackground"] = Color.FromRgb(251, 236, 239),
        ["HoverError"] = Color.FromRgb(128, 33, 50),
        ["PressedError"] = Color.FromRgb(104, 25, 39),
        ["OnAccent"] = Color.FromRgb(255, 255, 255)
    };

    private static readonly IReadOnlyDictionary<string, Color> DarkPalette = new Dictionary<string, Color>
    {
        ["Paper"] = Color.FromRgb(28, 30, 36),
        ["Rail"] = Color.FromRgb(36, 38, 46),
        ["HoverSurface"] = Color.FromRgb(49, 52, 62),
        ["Line"] = Color.FromRgb(57, 60, 70),
        ["Ink"] = Color.FromRgb(239, 240, 244),
        ["Muted"] = Color.FromRgb(177, 181, 192),
        ["InputSurface"] = Color.FromRgb(32, 34, 41),
        ["InputLine"] = Color.FromRgb(113, 119, 133),
        ["ScrollThumb"] = Color.FromRgb(104, 110, 124),
        ["DisabledSurface"] = Color.FromRgb(41, 43, 51),
        ["DisabledInk"] = Color.FromRgb(156, 160, 171),
        ["DisabledTabSurface"] = Color.FromRgb(58, 61, 72),
        ["DisabledTabInk"] = Color.FromRgb(195, 198, 207),
        ["Good"] = Color.FromRgb(111, 218, 168),
        ["GoodBackground"] = Color.FromRgb(31, 59, 48),
        ["Warn"] = Color.FromRgb(255, 204, 125),
        ["WarnBackground"] = Color.FromRgb(67, 52, 32),
        ["Error"] = Color.FromRgb(255, 143, 157),
        ["ErrorBackground"] = Color.FromRgb(75, 39, 47),
        ["HoverError"] = Color.FromRgb(255, 163, 174),
        ["PressedError"] = Color.FromRgb(227, 122, 137),
        ["OnAccent"] = Color.FromRgb(25, 27, 33)
    };

    private static bool listeningForSystemChanges;
    private static string activeKey = DefaultKey;

    public static IReadOnlyList<ThemeModeChoice> Choices { get; } =
    [
        new("light", "浅色"),
        new("dark", "深色"),
        new("system", "跟随系统")
    ];

    public static string ActivePaletteKey { get; private set; } = DefaultKey;
    public static bool IsDark => ActivePaletteKey == "dark";

    public static bool IsKnownKey(string? key) =>
        key is not null && Choices.Any(choice => choice.Key == key);

    public static string GetKey(string? key) => IsKnownKey(key) ? key! : DefaultKey;

    public static void ApplyStartupDefault() => Apply(DefaultKey);

    public static void Apply(string? key)
    {
        activeKey = GetKey(key);
        UpdateSystemListener(activeKey == "system");
        ApplyPalette(activeKey == "dark" || activeKey == "system" && ReadSystemDarkPreference());
        AccentThemeManager.Apply(AccentThemeManager.ActiveKey);
    }

    internal static void ApplySystemPreference(bool isDark)
    {
        if (activeKey != "system")
            return;

        ApplyPalette(isDark);
        AccentThemeManager.Apply(AccentThemeManager.ActiveKey);
    }

    public static void StopWatchingSystemTheme() => UpdateSystemListener(false);

    private static void ApplyPalette(bool isDark)
    {
        if (Application.Current is not { } application)
            return;

        ActivePaletteKey = isDark ? "dark" : "light";
        var palette = isDark ? DarkPalette : LightPalette;
        foreach (var (key, color) in palette)
            application.Resources[key] = new SolidColorBrush(color);
    }

    private static bool ReadSystemDarkPreference()
    {
        try
        {
            using var personalize = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return personalize?.GetValue("AppsUseLightTheme") is int usesLightTheme && usesLightTheme == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static void UpdateSystemListener(bool shouldListen)
    {
        if (shouldListen == listeningForSystemChanges)
            return;

        if (shouldListen)
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        else
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

        listeningForSystemChanges = shouldListen;
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        var application = Application.Current;
        if (application is null || application.Dispatcher.HasShutdownStarted)
            return;

        application.Dispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => ApplySystemPreference(ReadSystemDarkPreference())));
    }
}
