namespace XXB.Core.Fishing;

public readonly record struct FishCandidate(FishingPoint Point, double Score, double Width, double Height)
{
    public bool IsSchoolRepresentative { get; init; }
}

public sealed class FishingTargetTracker
{
    private const double MinimumChallengerScore = .80;
    private const double RequiredLead = .15;
    private static readonly TimeSpan RequiredLeadDuration = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan MaximumObservationGap = TimeSpan.FromMilliseconds(400);
    private const int MinimumChallengeObservations = 3;

    private FishCandidate? target;
    private TimeSpan targetSeen;
    private FishCandidate? challenger;
    private TimeSpan challengeStarted;
    private TimeSpan challengerSeen;
    private int challengeObservations;
    private bool targetIsSchool;

    public (double PreviousScore, double NewScore, TimeSpan LeadTime)? LastSwitch { get; private set; }
    public FishCandidate? CurrentTarget => target;
    public bool IsSchoolTarget => targetIsSchool;

    public FishingPoint? Select(IReadOnlyList<FishCandidate> candidates, TimeSpan now,
        bool allowSwitch = true, Func<FishCandidate, bool>? isArriving = null)
    {
        LastSwitch = null;
        if (target is not { } previous)
        {
            if (candidates.Count == 0)
                return null;
            target = candidates.MaxBy(candidate => candidate.Score);
            targetIsSchool = target.Value.IsSchoolRepresentative;
            targetSeen = now;
            return target.Value.Point;
        }

        var matched = Associate(previous, candidates, now - targetSeen);
        if (matched is { } current)
        {
            target = current with { IsSchoolRepresentative = targetIsSchool };
            targetSeen = now;
        }

        var comparisonTarget = matched ?? previous;
        if (!allowSwitch || matched is { } arrivingTarget && isArriving?.Invoke(arrivingTarget) == true)
        {
            ResetChallenge();
            return matched?.Point;
        }

        if (challenger is { } pending && now >= challengerSeen &&
            now - challengerSeen <= MaximumObservationGap &&
            Associate(pending, candidates, now - challengerSeen) is { } continued &&
            CanChallenge(continued, comparisonTarget))
        {
            challenger = continued;
            if (now > challengerSeen)
                challengeObservations++;
            challengerSeen = now;
            if (challengeObservations >= MinimumChallengeObservations &&
                now - challengeStarted >= RequiredLeadDuration)
            {
                LastSwitch = (comparisonTarget.Score, continued.Score, now - challengeStarted);
                target = continued;
                targetIsSchool = continued.IsSchoolRepresentative;
                targetSeen = now;
                ResetChallenge();
                return continued.Point;
            }
            return matched?.Point;
        }

        ResetChallenge();
        foreach (var candidate in candidates)
        {
            if (!CanChallenge(candidate, comparisonTarget) ||
                challenger is { } best && candidate.Score <= best.Score)
                continue;
            challenger = candidate;
        }
        if (challenger is not null)
            challengeStarted = challengerSeen = now;
        challengeObservations = challenger is null ? 0 : 1;
        return matched?.Point;
    }

    public void Reset()
    {
        target = null;
        targetIsSchool = false;
        targetSeen = default;
        ResetChallenge();
        LastSwitch = null;
    }

    private void ResetChallenge()
    {
        challenger = null;
        challengeStarted = challengerSeen = default;
        challengeObservations = 0;
    }

    private static bool CanChallenge(FishCandidate candidate, FishCandidate current) =>
        candidate.Score >= MinimumChallengerScore && candidate.Score >= current.Score + RequiredLead &&
        !SameDetection(candidate, current);

    private static FishCandidate? Associate(FishCandidate previous, IReadOnlyList<FishCandidate> candidates,
        TimeSpan elapsed)
    {
        var diagonal = Math.Sqrt(previous.Width * previous.Width + previous.Height * previous.Height);
        var radius = Math.Clamp(diagonal * Math.Clamp(.6 + 8 * elapsed.TotalSeconds, .6, 2), 16, 300);
        FishCandidate? best = null;
        var bestDistance = radius;
        foreach (var candidate in candidates)
        {
            var distance = Distance(previous, candidate);
            if (distance > bestDistance || !HasSpatialContinuity(previous, candidate) ||
                (distance == bestDistance && best is { } tied && candidate.Score <= tied.Score))
                continue;
            best = candidate;
            bestDistance = distance;
        }
        if (best is not { } nearest)
            return null;

        var margin = Math.Min(previous.Width, previous.Height) * .15;
        foreach (var candidate in candidates)
        {
            if (!SameDetection(candidate, nearest) && Distance(previous, candidate) <= Math.Min(radius, bestDistance + margin))
                return null;
        }
        return nearest;
    }

    private static bool HasSpatialContinuity(FishCandidate previous, FishCandidate candidate)
    {
        if (SameDetection(previous, candidate))
            return true;

        var left = Math.Max(previous.Point.X - previous.Width / 2, candidate.Point.X - candidate.Width / 2);
        var top = Math.Max(previous.Point.Y - previous.Height / 2, candidate.Point.Y - candidate.Height / 2);
        var right = Math.Min(previous.Point.X + previous.Width / 2, candidate.Point.X + candidate.Width / 2);
        var bottom = Math.Min(previous.Point.Y + previous.Height / 2, candidate.Point.Y + candidate.Height / 2);
        var intersection = Math.Max(0, right - left) * Math.Max(0, bottom - top);
        var union = previous.Width * previous.Height + candidate.Width * candidate.Height - intersection;
        return union > 0 && intersection / union >= .10;
    }

    private static bool SameDetection(FishCandidate a, FishCandidate b)
    {
        var width = Math.Min(a.Width, b.Width);
        var height = Math.Min(a.Height, b.Height);
        return Math.Abs(a.Point.X - b.Point.X) <= width * .25 &&
            Math.Abs(a.Point.Y - b.Point.Y) <= height * .25;
    }

    private static double Distance(FishCandidate a, FishCandidate b)
    {
        var dx = a.Point.X - b.Point.X;
        var dy = a.Point.Y - b.Point.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
