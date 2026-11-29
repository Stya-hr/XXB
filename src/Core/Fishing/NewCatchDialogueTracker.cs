using System.Text;

namespace XXB.Core.Fishing;

public sealed class NewCatchDialogueTracker
{
    private static readonly string[] FirstDialogueCues = ["第一次", "上", "了", "钓", "钩", "到"];

    public string? MatchedCue { get; private set; }

    public bool Observe(string? text, FishingStage stage)
    {
        if (stage != FishingStage.Reel)
        {
            Reset();
            return false;
        }

        if (MatchedCue is not null)
            return true;

        var normalized = Normalize(text);
        if (normalized.Length == 0)
            return false;

        MatchedCue = FindFirstDialogueCue(normalized);
        return MatchedCue is not null;
    }

    public void Reset() => MatchedCue = null;

    private static string? FindFirstDialogueCue(string text) =>
        FirstDialogueCues.FirstOrDefault(cue => text.Contains(cue, StringComparison.Ordinal));

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var normalized = new StringBuilder(text.Length);
        foreach (var character in text)
            if (char.IsLetterOrDigit(character))
                normalized.Append(character);
        return normalized.ToString();
    }
}
