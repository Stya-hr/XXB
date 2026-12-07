namespace XXB.Core.Fishing;

public sealed record FishSchool(IReadOnlyList<FishCandidate> Members)
{
    public double Left => Members.Min(fish => fish.Point.X - fish.Width / 2);
    public double Top => Members.Min(fish => fish.Point.Y - fish.Height / 2);
    public double Right => Members.Max(fish => fish.Point.X + fish.Width / 2);
    public double Bottom => Members.Max(fish => fish.Point.Y + fish.Height / 2);
    public double CenterX => (Left + Right) / 2;
    public double CenterY => (Top + Bottom) / 2;

    public FishCandidate CenterFish => Members
        .OrderBy(fish => Square(fish.Point.X - CenterX) + Square(fish.Point.Y - CenterY))
        .ThenByDescending(fish => fish.Score)
        .First();

    private static double Square(double value) => value * value;
}

public static class FishSchoolGrouping
{
    public static IReadOnlyList<FishSchool> Group(IReadOnlyList<FishCandidate> candidates,
        int centerDistancePixels)
    {
        var distance = Math.Max(1, centerDistancePixels);
        var distanceSquared = (double)distance * distance;
        var remaining = candidates.ToList();
        var schools = new List<FishSchool>();
        while (remaining.Count > 0)
        {
            var group = new List<FishCandidate> { remaining[^1] };
            remaining.RemoveAt(remaining.Count - 1);
            for (var i = 0; i < group.Count; i++)
            for (var j = remaining.Count - 1; j >= 0; j--)
            {
                var dx = remaining[j].Point.X - group[i].Point.X;
                var dy = remaining[j].Point.Y - group[i].Point.Y;
                if (dx * dx + dy * dy >= distanceSquared)
                    continue;
                group.Add(remaining[j]);
                remaining.RemoveAt(j);
            }
            schools.Add(new(group));
        }
        return schools;
    }

    public static IReadOnlyList<FishCandidate> CollapseToTargets(IReadOnlyList<FishCandidate> candidates,
        int minimumCount, int centerDistancePixels)
    {
        minimumCount = Math.Max(1, minimumCount);
        var targets = new List<FishCandidate>();
        foreach (var school in Group(candidates, centerDistancePixels))
        {
            if (school.Members.Count >= minimumCount)
                targets.Add(school.CenterFish with { IsSchoolRepresentative = true });
            else
                targets.AddRange(school.Members);
        }
        return targets;
    }
}
