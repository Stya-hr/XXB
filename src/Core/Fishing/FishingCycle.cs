namespace XXB.Core.Fishing;

public enum FishingStage { Search, Align, Cast, Drag, Bite, Reel }
public enum FishingTransitionReason
{
    FishLocated, FishLost, CastDisabled, CastAligned, FloatLocated, FloatTimeout, FloatLost,
    DragUnverified, DragAligned, DragLimit, BiteDetected, BiteTimeout, NewCatch, ToolVisible, ReelTimeout
}

public readonly record struct FishingTransition(FishingTransitionReason Reason, TimeSpan StageElapsed, string? Evidence = null);
public enum ActionKind { Move, Forward, PressLeft, ReleaseLeft, ClickLeft, ClickNewCatchRegion }
public readonly record struct FishingAction(ActionKind Kind, int X = 0, int Y = 0, bool ReelOnly = false);
public readonly record struct FishingPoint(double X, double Y, int ClassId);
public readonly record struct FishingFrame(FishingPoint? Fish, FishingPoint? Float, bool Bite,
    bool Tool, bool RedLine, bool LowStamina = false, bool NewCatch = false, string? NewCatchCue = null);

public sealed class FishingCycle(FishingOptions? settings = null)
{
    private const int InitialDown = 750;
    private const int LostGraceMilliseconds = 1000;
    private readonly FishingOptions options = settings ?? new();
    private readonly CastMotionOptions cast = settings?.CastMotion ?? new();
    private readonly Queue<(TimeSpan Time, bool Seen)> detections = new();
    private TimeSpan entered;
    private TimeSpan? readySince;
    private TimeSpan? fishLostSince;
    private TimeSpan? floatLostSince;
    private TimeSpan lastTick;
    private double moveSeconds = .2;
    private bool centerAligned;
    private int moves;
    public FishingStage Stage { get; private set; }
    public FishingTransition? LastTransition { get; private set; }
    public bool IsDragArrivalPending => Stage == FishingStage.Drag && readySince.HasValue;

    public bool IsAtDragArrival(FishingPoint target, FishingPoint? bobber)
    {
        if (!cast.ClosedLoop || bobber is not { ClassId: 1 } current)
            return false;
        var (dx, dy) = DragOffset(target, current);
        return Math.Sqrt(dx * dx + dy * dy) < cast.Arrival;
    }

    private static (double X, double Y) DragOffset(FishingPoint target, FishingPoint bobber) =>
        (target.X + 30 - bobber.X, target.Y - 30 - bobber.Y);

    public FishingAction[] Tick(FishingFrame frame, TimeSpan now)
    {
        LastTransition = null;
        if (now > lastTick)
            moveSeconds = Math.Clamp((now - lastTick).TotalSeconds, .01, .2);
        lastTick = now;
        switch (Stage)
        {
            case FishingStage.Search:
                if (options.Reel && frame.Bite)
                {
                    Enter(FishingStage.Reel, now, FishingTransitionReason.BiteDetected);
                    return [new(ActionKind.PressLeft, ReelOnly: true)];
                }
                if (!options.AutoFind)
                    return [];
                detections.Enqueue((now, frame.Fish.HasValue));
                while (detections.Count > 0 && now - detections.Peek().Time > TimeSpan.FromSeconds(1))
                    detections.Dequeue();
                if (detections.Count >= 5 && frame.Fish.HasValue &&
                    detections.Count(sample => sample.Seen) * 2 >= detections.Count)
                {
                    Enter(FishingStage.Align, now, FishingTransitionReason.FishLocated);
                    return [new(ActionKind.Move, 0, InitialDown)];
                }
                return [];

            case FishingStage.Align:
                if (frame.Fish is not { } fish)
                {
                    if (LostFor(ref fishLostSince, now, LostGraceMilliseconds))
                        Enter(FishingStage.Search, now, FishingTransitionReason.FishLost);
                    return [];
                }
                fishLostSince = null;
                if (!centerAligned)
                {
                    var low = options.LeftEnd * 19.2;
                    var high = options.RightStart * 19.2;
                    if (fish.X < low || fish.X > high)
                        return [Move((fish.X - (low + high) / 2) * 0.7, 0, options.Find.TurnSpeed)];
                    centerAligned = true;
                    return [new(ActionKind.Forward)];
                }
                var position = fish.X / 19.2;
                if (!(position >= options.LeftStart && position <= options.LeftEnd ||
                      position >= options.RightStart && position <= options.RightEnd))
                {
                    readySince = null;
                    return [Move((fish.X - (options.LeftStart + options.LeftEnd) * 9.6) * 0.7, 0, options.Find.TurnSpeed)];
                }
                if (!options.Cast)
                {
                    Enter(FishingStage.Search, now, FishingTransitionReason.CastDisabled);
                    return [];
                }
                readySince ??= now;
                if (now - readySince >= TimeSpan.FromSeconds(options.RangeDwell))
                {
                    Enter(FishingStage.Cast, now, FishingTransitionReason.CastAligned);
                    return [new(ActionKind.PressLeft)];
                }
                return [];

            case FishingStage.Cast:
                if (now - entered < TimeSpan.FromSeconds(options.FloatTimeout))
                    return [];
                if (frame.Float.HasValue)
                {
                    Enter(FishingStage.Drag, now, FishingTransitionReason.FloatLocated);
                    return [];
                }
                Enter(FishingStage.Align, now, FishingTransitionReason.FloatTimeout);
                return [new(ActionKind.ReleaseLeft)];

            case FishingStage.Drag:
                if (frame.Fish.HasValue)
                    fishLostSince = null;
                if (frame.Float.HasValue)
                    floatLostSince = null;
                if (frame.Fish is not { } target || frame.Float is not { } bobber)
                {
                    readySince = null;
                    var fishLost = frame.Fish is null && LostFor(ref fishLostSince, now, LostGraceMilliseconds);
                    if (fishLost ||
                        frame.Float is null && LostFor(ref floatLostSince, now, LostGraceMilliseconds))
                    {
                        Enter(FishingStage.Search, now, fishLost ? FishingTransitionReason.FishLost : FishingTransitionReason.FloatLost);
                        return [new(ActionKind.ReleaseLeft)];
                    }
                    return [];
                }
                var (dx, dy) = DragOffset(target, bobber);
                if (!cast.ClosedLoop)
                {
                    Enter(options.Reel ? FishingStage.Bite : FishingStage.Search, now, FishingTransitionReason.DragUnverified);
                    return [new(ActionKind.Move, (int)dx, (int)dy), new(ActionKind.ReleaseLeft)];
                }
                if (IsAtDragArrival(target, bobber))
                    readySince ??= now;
                else
                    readySince = null;

                if (readySince.HasValue)
                {
                    if (now - readySince >= TimeSpan.FromMilliseconds(cast.HoldMilliseconds))
                    {
                        Enter(options.Reel ? FishingStage.Bite : FishingStage.Search, now, FishingTransitionReason.DragAligned);
                        return [new(ActionKind.ReleaseLeft)];
                    }
                    return [];
                }
                if (++moves > 200)
                {
                    Enter(FishingStage.Search, now, FishingTransitionReason.DragLimit);
                    return [new(ActionKind.ReleaseLeft)];
                }
                return [Move(dx, dy, cast.DragSpeed)];

            case FishingStage.Bite:
                if (frame.Bite)
                {
                    Enter(FishingStage.Reel, now, FishingTransitionReason.BiteDetected);
                    return [new(ActionKind.PressLeft, ReelOnly: true)];
                }
                if (now - entered >= TimeSpan.FromSeconds(options.BiteTimeout))
                {
                    Enter(FishingStage.Search, now, FishingTransitionReason.BiteTimeout);
                    return [new(ActionKind.ClickLeft, ReelOnly: true)];
                }
                return [];

            case FishingStage.Reel:
                if (frame.NewCatch && frame.Tool)
                {
                    Enter(FishingStage.Search, now, FishingTransitionReason.NewCatch, frame.NewCatchCue);
                    return [new(ActionKind.ReleaseLeft, ReelOnly: true)];
                }
                if (frame.NewCatch)
                {
                    if (now - entered > TimeSpan.FromSeconds(60))
                    {
                        Enter(FishingStage.Search, now, FishingTransitionReason.ReelTimeout);
                        return [new(ActionKind.ReleaseLeft, ReelOnly: true)];
                    }
                    return [
                        new(ActionKind.ReleaseLeft, ReelOnly: true),
                        new(ActionKind.ClickNewCatchRegion, ReelOnly: true)
                    ];
                }
                if ((frame.Tool && now - entered > TimeSpan.FromSeconds(1)) ||
                    now - entered > TimeSpan.FromSeconds(60))
                {
                    Enter(FishingStage.Search, now,
                        frame.Tool && now - entered > TimeSpan.FromSeconds(1)
                            ? FishingTransitionReason.ToolVisible
                            : FishingTransitionReason.ReelTimeout);
                    return [new(ActionKind.ReleaseLeft, ReelOnly: true)];
                }
                if (options.Stamina && frame.LowStamina)
                    return [new(ActionKind.ReleaseLeft, ReelOnly: true)];
                return frame.RedLine
                    ? [new(ActionKind.ReleaseLeft, ReelOnly: true),
                        new(ActionKind.ClickLeft, X: Math.Clamp(options.ReelVision.RedLineClickCount, 1, 10), ReelOnly: true)]
                    : [new(ActionKind.PressLeft, ReelOnly: true)];

            default:
                return [];
        }
    }

    public void Reset(TimeSpan now) => Enter(FishingStage.Search, now);

    private static bool LostFor(ref TimeSpan? since, TimeSpan now, int milliseconds)
    {
        since ??= now;
        return now - since >= TimeSpan.FromMilliseconds(milliseconds);
    }

    private void Enter(FishingStage stage, TimeSpan now, FishingTransitionReason? reason = null, string? evidence = null)
    {
        LastTransition = reason is { } value ? new(value, now - entered, evidence) : null;
        Stage = stage;
        entered = now;
        readySince = null;
        fishLostSince = floatLostSince = null;
        moves = 0;
        centerAligned = false;
        if (stage == FishingStage.Search)
            detections.Clear();
    }

    private FishingAction Move(double x, double y, int speed)
    {
        var distance = Math.Sqrt(x * x + y * y);
        var scale = distance == 0 ? 1 : Math.Min(1, speed * moveSeconds / distance);
        return new(ActionKind.Move, (int)(x * scale), (int)(y * scale));
    }
}
