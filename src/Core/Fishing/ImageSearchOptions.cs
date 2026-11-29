namespace XXB.Core.Fishing;

public enum FishingImageSlot { Bite, Tool, NewCatch1, NewCatch2, NewCatch3 }

public sealed record ImageSearchOptions(
    int Similarity = 80, string? Asset = null);
