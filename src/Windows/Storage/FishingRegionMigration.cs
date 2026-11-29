using System.Text.Json;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;

namespace XXB.Windows.Storage;

public static class FishingRegionMigration
{
    internal static WindowRegion General(int ignoreTop) => WindowRegion.FromEdges(0, Top(ignoreTop),
        WindowRegion.ReferenceWidth, WindowRegion.ReferenceHeight);

    internal static WindowRegion Patrol(WhiteLineOptions feet, int left, int up, int right, int down, int ignoreTop) =>
        WindowRegion.FromEdges(feet.FeetX - left, Math.Max(feet.FeetY - up, Top(ignoreTop)),
            feet.FeetX + right, feet.FeetY + down);

    private static int Top(int percent) => percent * WindowRegion.ReferenceHeight / 100;

    public static FishingOptions Restore(FishingOptions options, JsonElement document, out bool migrated)
    {
        var find = options.Find ?? new();
        var feet = options.WhiteLine ?? new();
        var stamina = options.StaminaVision ?? new();
        var reel = options.ReelVision ?? new();
        var patrol = find.PatrolRegion;
        var general = find.GeneralRegion;
        migrated = false;

        // The old positional fields were written even when their values matched the defaults.
        if (Property(document, "Find", out var fields))
        {
            var ignoreTop = Number(fields, "IgnoreTop", 0, 0, 30);
            if (!Property(fields, "PatrolRegion", out _))
            {
                patrol = Patrol(feet, Number(fields, "Left", 656, 100, 1200), Number(fields, "Up", 469, 100, 900),
                    Number(fields, "Right", 227, -1200, 1200), Number(fields, "Down", 0, -900, 900), ignoreTop);
                migrated = true;
            }
            if (!Property(fields, "GeneralRegion", out _))
            {
                general = General(ignoreTop);
                migrated = true;
            }
        }
        else if (Property(document, "WhiteLine", out _))
        {
            // Old partial settings without Find still used the default offsets around their own feet.
            patrol = Patrol(feet, 656, 469, 227, 0, 0);
            migrated = true;
        }

        var staminaRegion = stamina.Region;
        if (Property(document, "StaminaVision", out fields) && !Property(fields, "Region", out _))
        {
            staminaRegion = FromEdges(fields, "", new StaminaVisionOptions().Region);
            migrated = true;
        }

        var bite = reel.BiteRegion;
        var tension = reel.TensionRegion;
        if (Property(document, "ReelVision", out fields))
        {
            var defaults = new ReelVisionOptions();
            if (!Property(fields, "BiteRegion", out _))
            {
                bite = FromEdges(fields, "Bite", defaults.BiteRegion);
                migrated = true;
            }
            if (!Property(fields, "TensionRegion", out _))
            {
                tension = FromEdges(fields, "Line", defaults.TensionRegion);
                migrated = true;
            }
        }

        var restored = options with
        {
            Find = find with { PatrolRegion = patrol.Normalize(), GeneralRegion = general.Normalize() },
            WhiteLine = feet,
            StaminaVision = stamina with { Region = staminaRegion.Normalize() },
            ReelVision = reel with { BiteRegion = bite.Normalize(), TensionRegion = tension.Normalize() }
        };
        migrated |= restored != options;
        return restored;
    }

    private static WindowRegion FromEdges(JsonElement fields, string prefix, WindowRegion fallback) =>
        WindowRegion.FromEdges(Number(fields, prefix + "Left", fallback.X), Number(fields, prefix + "Top", fallback.Y),
            Number(fields, prefix + "Right", fallback.Right), Number(fields, prefix + "Bottom", fallback.Bottom));

    private static int Number(JsonElement document, string name, int fallback,
        int min = int.MinValue, int max = int.MaxValue) =>
        Property(document, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? Math.Clamp(number, min, max) : fallback;

    private static bool Property(JsonElement document, string name, out JsonElement value)
    {
        value = default;
        return document.ValueKind == JsonValueKind.Object && document.TryGetProperty(name, out value);
    }
}
