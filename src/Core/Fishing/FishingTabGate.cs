namespace XXB.Core.Fishing;

public enum FishingTabGateResult { Waiting, ClickLeft, Passed, TimedOut }

public sealed class FishingTabGate
{
    private static readonly TimeSpan MissingBeforeClick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WaitAfterClick = TimeSpan.FromSeconds(2);
    private TimeSpan? missingSince;
    private TimeSpan? clickedAt;
    private bool clickRequested;

    public bool IsActive => missingSince.HasValue || clickedAt.HasValue || clickRequested;

    public bool NeedsObservation(TimeSpan now) =>
        clickedAt is not { } clickTime || now - clickTime >= WaitAfterClick;

    public FishingTabGateResult Observe(bool tabVisible, TimeSpan now)
    {
        if (clickedAt is { } clickTime)
        {
            if (now - clickTime < WaitAfterClick)
                return FishingTabGateResult.Waiting;

            return tabVisible ? FishingTabGateResult.Passed : FishingTabGateResult.TimedOut;
        }

        if (clickRequested)
            return FishingTabGateResult.Waiting;

        if (tabVisible)
        {
            missingSince = null;
            return FishingTabGateResult.Passed;
        }

        missingSince ??= now;
        if (now - missingSince < MissingBeforeClick)
            return FishingTabGateResult.Waiting;

        clickRequested = true;
        return FishingTabGateResult.ClickLeft;
    }

    public void MarkClickPerformed(TimeSpan now)
    {
        if (!clickRequested)
            throw new InvalidOperationException("No Tab-gate click is pending.");

        clickRequested = false;
        clickedAt = now;
    }

    public void CancelClickRequest() => clickRequested = false;

    public void Reset()
    {
        missingSince = null;
        clickedAt = null;
        clickRequested = false;
    }
}
