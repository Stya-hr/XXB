using System.Diagnostics;
using System.IO;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;
using XXB.Windows.Inference;
using XXB.Windows.Input;

namespace XXB.Desktop.Session;

internal sealed partial class WorkingSession
{
    private static readonly TimeSpan DefaultFishingFrameDelay = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan TransientCaptureGracePeriod = TimeSpan.FromSeconds(1);
    private const float DragFishDetectionThreshold = .30f;
    private readonly FishingInput input = new();
    private long patrolMovementUntil;
    private TimeSpan backOffUntil;
    private TimeSpan seaPushStart;
    private TimeSpan seaPushUntil;
    private MovementKeys lastPatrolSide = MovementKeys.Right;
    private bool isReeling;

    internal static int NextNewCatchClickIntervalMilliseconds() => Random.Shared.Next(200, 601);

    internal static bool ShouldWaitForFishingWindow(bool safeMode, bool isForeground, bool backgroundReel) =>
        !safeMode && !isForeground && !backgroundReel;

    private async Task RunFishingAsync(CancellationToken cancellationToken, FishingRunLog? runLog = null)
    {
        var options = settings.Fishing ?? new();
        using var fish = options.AutoFind ? new YoloRoute(this, YoloModelKind.Fish, cancellationToken) : null;
        using var vision = options.Reel || options.Stamina || options.AutoFind || options.AutoPatrol
            ? new FishingVision(Path.Combine(AppContext.BaseDirectory, "assets", "templates"),
                options.ReelVision, options.Reel, store.DataDirectory,
                toolDetectionEnabled: options.AutoPatrol)
            : null;
        var useCoast = options.PatrolMethod == PatrolMethod.Coastline;
        var coastOptions = options.Coastline ?? new();
        using var line = new YoloRoute(this, useCoast ? YoloModelKind.Coastline : YoloModelKind.WhiteLine, cancellationToken);
        using var coastMotion = useCoast ? new CoastlineMotion() : null;
        var cycle = new FishingCycle(options);
        var castTarget = new FishingTargetTracker();
        (nint Window, uint ProcessId) castWindow = default;
        var lineOptions = options.WhiteLine ?? new();
        var findOptions = options.Find ?? new();
        using var detector = new FishingDetectionLoop(capture, fish, line, vision, coastMotion,
            lineOptions, coastOptions, useCoast, cancellationToken);
        string? lastModelError = null;
        WhiteLinePatrol? patrol = null;
        CoastlinePatrol? coast = null;
        var coastPatrolActive = false;
        CoastlineDecision previousCoastAction = default;
        var lastCoastPhase = string.Empty;
        var clock = Stopwatch.StartNew();
        var lastPatrolMode = (bool?)null;
        var alignEnteredAt = TimeSpan.Zero;
        var nextAlignDiagnostic = TimeSpan.Zero;
        var nextSearchDiagnostic = TimeSpan.Zero;
        var biteCaptureDelay = TimeSpan.FromMilliseconds(Math.Clamp(options.BiteCaptureIntervalMilliseconds,
            FishingOptions.MinimumBiteCaptureIntervalMilliseconds,
            FishingOptions.MaximumBiteCaptureIntervalMilliseconds));
        var redLineAllowedAt = TimeSpan.Zero;
        var redLineClicking = false;
        var nextBiteScan = TimeSpan.Zero;
        var searchDelay = TimeSpan.FromSeconds(options.AutoFind ? findOptions.WaitSeconds : 0);
        var searchCooldown = searchDelay;
        TimeSpan? navigationTabMissingSince = null;
        TimeSpan? navigationTabClickedAt = null;
        TimeSpan? navigationTabNextClickAt = null;
        var lastNavigationTabCheckedAt = TimeSpan.MinValue;
        long sequence = 0;
        string? loggedNewCatchCue = null;
        var nextNewCatchClick = TimeSpan.Zero;
        var redLineClickHoldMilliseconds = Math.Clamp(options.ReelVision.RedLineClickHoldMilliseconds,
            ReelVisionOptions.MinimumRedLineClickTimingMilliseconds, ReelVisionOptions.MaximumRedLineClickTimingMilliseconds);
        var redLineClickIntervalMilliseconds = Math.Clamp(options.ReelVision.RedLineClickIntervalMilliseconds,
            ReelVisionOptions.MinimumRedLineClickTimingMilliseconds, ReelVisionOptions.MaximumRedLineClickTimingMilliseconds);
        var currentCaptureDelay = DefaultFishingFrameDelay;
        TimeSpan? transientCaptureMissingSince = null;
        capture.SetFrameDelay(currentCaptureDelay);
        void ResetCycle()
        {
            cycle.Reset(clock.Elapsed);
            castTarget.Reset();
            castWindow = default;
        }
        void ResetNavigationTabGuard()
        {
            navigationTabMissingSince = null;
            navigationTabClickedAt = null;
            navigationTabNextClickAt = null;
            lastNavigationTabCheckedAt = TimeSpan.MinValue;
        }
        void PauseCoastPatrol()
        {
            coast?.ResetNavigation();
            coastPatrolActive = false;
        }
        void UpdateCaptureDelay(FishingStage stage)
        {
            var requestedDelay = stage == FishingStage.Bite
                ? biteCaptureDelay
                : DefaultFishingFrameDelay;
            if (requestedDelay == currentCaptureDelay)
                return;

            currentCaptureDelay = requestedDelay;
            capture.SetFrameDelay(requestedDelay);
        }
        bool PauseForTransientCaptureGap(CaptureResult result)
        {
            if (result.RetryDelay is null)
            {
                transientCaptureMissingSince = null;
                return false;
            }

            var firstTransientFrameGap = transientCaptureMissingSince is null;
            transientCaptureMissingSince ??= clock.Elapsed;
            if (capture.LastCapturedFrame is { } lastCapture)
                sequence = Math.Max(sequence, lastCapture.Sequence);
            if (clock.Elapsed - transientCaptureMissingSince.Value >= TransientCaptureGracePeriod)
                return false;

            ReleaseFishingInput();
            if (firstTransientFrameGap)
            {
                patrol = null;
                PauseCoastPatrol();
                detector.ResetMotion();
                previousCoastAction = default;
                SetPhase(ModuleId.Fishing, result.Reason ?? "等待截图");
            }
            return true;
        }
        long sprintPressedAt = 0;
        // 奔跑：检测线程每轮采样左 Shift 的物理状态，这里只在「该按却没按」时补按，两次补按间隔 ≥1 秒。
        void SetSprint(bool wanted, CapturedFrame frame, FishingDetectionSnapshot snapshot)
        {
            if (!wanted || SafeMode || !FishingInput.IsForeground(frame))
            {
                input.ReleaseSprint();
                sprintPressedAt = 0;
                return;
            }

            // 观测帧早于上次按键时状态未知，先等一帧新数据，避免连按。
            if (snapshot.SprintHeld || snapshot.CapturedAt <= sprintPressedAt)
                return;
            if (sprintPressedAt != 0 &&
                Stopwatch.GetElapsedTime(sprintPressedAt) < TimeSpan.FromSeconds(1))
                return;
            input.PressSprint();
            sprintPressedAt = Stopwatch.GetTimestamp();
        }
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                UpdateCaptureDelay(cycle.Stage);
                var frameStage = cycle.Stage;
                var needsFishDetection = frameStage is FishingStage.Search or FishingStage.Align or
                    FishingStage.Cast or FishingStage.Drag;
                var needPatrol = options.AutoPatrol && frameStage == FishingStage.Search &&
                    clock.Elapsed >= searchCooldown;
                if (SafeMode)
                    ResetNavigationTabGuard();
                var navigationTabRecovery = navigationTabMissingSince.HasValue;
                var checkNavigationTab = !SafeMode && options.AutoPatrol &&
                    frameStage == FishingStage.Search && (needPatrol || navigationTabRecovery);

                var live = capture.Latest;
                if (live.Frame is not { } liveFrame)
                {
                    if (PauseForTransientCaptureGap(live))
                    {
                        await Task.Delay(40, cancellationToken);
                        continue;
                    }

                    FishingPreview = null;
                    detector.Submit(new FishingDetectionRequest { Stage = frameStage });
                    ResetNavigationTabGuard();
                    ReleaseFishingInput();
                    patrol = null;
                    PauseCoastPatrol();
                    detector.ResetMotion();
                    previousCoastAction = default;
                    ResetCycle();
                    SetPhase(ModuleId.Fishing, live.Reason ?? "等待画面");
                    await Task.Delay(40, cancellationToken);
                    continue;
                }
                transientCaptureMissingSince = null;
                if (ShouldWaitForFishingWindow(SafeMode, FishingInput.IsForeground(liveFrame), BackgroundReel))
                {
                    FishingPreview = null;
                    detector.Submit(new FishingDetectionRequest { Stage = frameStage });
                    ResetNavigationTabGuard();
                    ReleaseFishingInput();
                    patrol = null;
                    PauseCoastPatrol();
                    detector.ResetMotion();
                    previousCoastAction = default;
                    ResetCycle();
                    SetPhase(ModuleId.Fishing, "等待目标窗口回到前台");
                    await Task.Delay(100, cancellationToken);
                    continue;
                }

                var listen = options.Reel && frameStage == FishingStage.Search && clock.Elapsed >= nextBiteScan;
                var patrolModeNow = needPatrol && (patrol is not null || coast is not null);
                var showPreview = PreviewVisible || OverlayVisible;
                var radius = patrol?.Radius ?? lineOptions.OuterRadius;
                var confidence = GetInference(InferenceTask.Detection).Threshold / 100f;
                detector.Submit(new FishingDetectionRequest
                {
                    Stage = frameStage,
                    DetectFish = needsFishDetection && fish is not null,
                    DetectLine = needPatrol && !navigationTabRecovery && !useCoast && line is not null,
                    DetectCoast = needPatrol && !navigationTabRecovery && useCoast && line is not null,
                    ListenForBite = listen,
                    SprintPatrol = needPatrol && navigationTabMissingSince is null && !SafeMode,
                    DetectNavigationTab = checkNavigationTab,
                    ShowPreview = showPreview,
                    FishThreshold = frameStage == FishingStage.Drag
                        ? Math.Min(confidence, DragFishDetectionThreshold)
                        : confidence,
                    FloatThreshold = options.FloatThreshold / 100f,
                    AlternateFloatThreshold = options.AlternateFloatThreshold / 100f,
                    SearchRegion = needsFishDetection && fish is not null ? findOptions.Region(patrolModeNow) : null,
                    OverlapThreshold = findOptions.OverlapThreshold,
                    IncludeFishCandidates = frameStage is FishingStage.Align or FishingStage.Cast or FishingStage.Drag,
                    LineThreshold = GetInference(InferenceTask.LineSegmentation).Threshold / 100f,
                    LineRadius = radius,
                    SafeMode = SafeMode,
                    PreviousCoastAction = patrolMovementUntil == 0 ? default : previousCoastAction,
                    FishModel = GetInference(InferenceTask.Detection),
                    LineModel = GetInference(InferenceTask.LineSegmentation),
                });

                // 咬钩阶段对时延最敏感，其余阶段放宽等待，避免检测慢时空转。
                var waitTimeout = frameStage is FishingStage.Bite or FishingStage.Reel
                    ? TimeSpan.FromMilliseconds(10)
                    : TimeSpan.FromMilliseconds(30);
                var snapshot = await detector.WaitAsync(sequence, waitTimeout, cancellationToken);
                if (snapshot is null)
                    continue;

                sequence = snapshot.FrameSequence;
                var frame = snapshot.Frame;
                var currentCapture = capture.Latest;
                if (currentCapture.Frame is null)
                {
                    if (PauseForTransientCaptureGap(currentCapture))
                    {
                        await Task.Delay(40, cancellationToken);
                        continue;
                    }

                    ReleaseFishingInput();
                    ResetCycle();
                    continue;
                }
                if (snapshot.ModelError is { } modelError && modelError != lastModelError)
                {
                    lastModelError = modelError;
                    Log(LogLevel.Error, "推理", modelError);
                }
                if (frameStage is (FishingStage.Cast or FishingStage.Drag) &&
                    castWindow != (frame.Window, frame.ProcessId))
                {
                    ReleaseFishingInput();
                    ResetCycle();
                    continue;
                }
                WindowRegion? searchRegion = snapshot.SearchRegion;
                if (lastPatrolMode != patrolModeNow)
                {
                    lastPatrolMode = patrolModeNow;
                    var region = findOptions.Region(patrolModeNow);
                    Log(LogLevel.Normal, "钓鱼",
                        $"鱼检测区域切换为{(patrolModeNow ? "寻路带" : "全屏")}｜" +
                        $"{region.X},{region.Y} {region.Width}x{region.Height}");
                }
                var now = clock.Elapsed;
                if (checkNavigationTab && snapshot.NavigationTabVisible is { } tabVisible &&
                    snapshot.NavigationTabCheckedAt > lastNavigationTabCheckedAt)
                {
                    lastNavigationTabCheckedAt = snapshot.NavigationTabCheckedAt;
                    if (tabVisible)
                    {
                        if (navigationTabMissingSince.HasValue)
                        {
                            Log(LogLevel.Normal, "钓鱼", "寻路 Tab 已恢复，清空找鱼样本并继续");
                            ResetNavigationTabGuard();
                            ResetCycle();
                            searchCooldown = now + searchDelay;
                            patrol = null;
                            PauseCoastPatrol();
                            detector.ResetMotion();
                            previousCoastAction = default;
                            ReleasePatrolMovement();
                        }
                    }
                    else
                    {
                        if (!navigationTabMissingSince.HasValue)
                        {
                            navigationTabMissingSince = now;
                            Log(LogLevel.Normal, "钓鱼", "寻路时未检测到右下角 Tab，暂停巡路并继续确认");
                            patrol = null;
                            PauseCoastPatrol();
                            detector.ResetMotion();
                            previousCoastAction = default;
                            ReleasePatrolMovement();
                        }

                        if (navigationTabClickedAt is null &&
                            navigationTabMissingSince is { } missingSince &&
                            now - missingSince >= TimeSpan.FromSeconds(1))
                        {
                            navigationTabClickedAt = now;
                            navigationTabNextClickAt = now + TimeSpan.FromSeconds(2);
                            Log(LogLevel.Warning, "钓鱼", "右下角 Tab 连续缺失 1 秒，点击左键尝试恢复");
                            input.ReleaseMouse();
                            input.Apply(frame, new FishingAction(ActionKind.PressLeft), SafeMode, false);
                            try { await Task.Delay(50, cancellationToken); }
                            finally { input.ReleaseMouse(); }
                        }
                        else if (navigationTabClickedAt is { } clickedAt &&
                            now - clickedAt >= TimeSpan.FromSeconds(10))
                        {
                            Log(LogLevel.Error, "钓鱼", "左键点击后等待 10 秒，右下角 Tab 仍未恢复，停止钓鱼");
                            runLog?.SetStopReason("寻路 Tab 恢复失败，已停止钓鱼");
                            SetModuleRunning(ModuleId.Fishing, false);
                            throw new OperationCanceledException(cancellationToken);
                        }
                        else if (navigationTabNextClickAt is { } nextClickAt && now >= nextClickAt)
                        {
                            navigationTabNextClickAt = now + TimeSpan.FromSeconds(2);
                            Log(LogLevel.Warning, "钓鱼", "右下角 Tab 仍未恢复，间隔 2 秒再次点击左键");
                            input.ReleaseMouse();
                            input.Apply(frame, new FishingAction(ActionKind.PressLeft), SafeMode, false);
                            try { await Task.Delay(50, cancellationToken); }
                            finally { input.ReleaseMouse(); }
                        }
                    }
                }

                var navigationTabPaused = navigationTabMissingSince.HasValue;
                var detections = snapshot.Detections;
                var floatPosition = detections.Float;
                if (frameStage is FishingStage.Cast or FishingStage.Drag)
                {
                    var lockSchoolTarget = castTarget.IsSchoolTarget;
                    var allowSwitch = frameStage == FishingStage.Drag && !lockSchoolTarget &&
                        floatPosition.HasValue && !cycle.IsDragArrivalPending;
                    var candidates = detections.FishCandidates ?? [];
                    var targets = lockSchoolTarget
                        ? candidates
                        : FishSchoolGrouping.CollapseToTargets(candidates,
                            options.FishSchoolMinimumCount, options.FishSchoolCenterDistancePixels);
                    var selected = castTarget.Select(targets, now, allowSwitch,
                        candidate => cycle.IsAtDragArrival(candidate, floatPosition));
                    detections = detections with
                    {
                        Fish = selected,
                        SelectedFish = selected.HasValue ? castTarget.CurrentTarget : null
                    };
                    if (castTarget.LastSwitch is { } change)
                        Log(LogLevel.Normal, "钓鱼",
                            $"拖漂换鱼｜原鱼 {change.PreviousScore:F2} → 新鱼 {change.NewScore:F2}｜持续领先 {change.LeadTime.TotalMilliseconds:F0} ms");
                }
                var fishPosition = detections.Fish;
                var fishSighted = cycle.HasRecentFishHit(now);
                if (cycle.Stage == FishingStage.Search && fishSighted && !navigationTabPaused)
                    searchCooldown = now + searchDelay;
                var direction = snapshot.Direction;
                var patrolPreview = snapshot.Patrol;
                var coastObservation = snapshot.Coast;
                var patrolDecision = default(CoastlineDecision);
                if (needPatrol && !navigationTabPaused && snapshot.LineReady && !fishSighted)
                {
                    CoastlineDecision decision;
                    if (coastObservation is { } observation)
                    {
                        coast ??= new CoastlinePatrol(coastOptions);
                        coastPatrolActive = true;
                        decision = coast.Update(observation, now, SafeMode,
                            snapshot.SprintHeld || input.IsSprintHeld);
                        if (decision.Phase != lastCoastPhase)
                        {
                            lastCoastPhase = decision.Phase;
                            // 只在换向、记忆保持或进入"找海岸/扫描海岸"时回报，避免绕码头阶段刷屏。
                            if (decision.DirectionChanged || decision.FromMemory ||
                                decision.Phase is "寻找海岸" or "扫描海岸")
                                Log(LogLevel.Normal, "钓鱼", decision.Phase);
                        }
                        previousCoastAction = SafeMode ? default : decision;
                    }
                    else
                    {
                        PauseCoastPatrol();
                        patrol ??= new WhiteLinePatrol(lineOptions);
                        var white = patrol.Update(direction, now, SafeMode, options.LineTurn);
                        decision = new(white.Keys, white.Turn ? options.LineTurn : 0,
                            white.Keys == MovementKeys.None ? "寻找白线" : "沿白线巡线", white.Stop);
                    }
                    input.SetMovement(frame, decision.Keys, SafeMode);
                    patrolDecision = decision;
                    // 记住巡线用的是哪个侧向键，冷却时的向海贴近要跟着顺时针/逆时针走。
                    if ((decision.Keys & MovementKeys.Left) != 0)
                        lastPatrolSide = MovementKeys.Left;
                    else if ((decision.Keys & MovementKeys.Right) != 0)
                        lastPatrolSide = MovementKeys.Right;
                    patrolMovementUntil = SafeMode || decision.Keys == MovementKeys.None
                        ? 0 : Environment.TickCount64 + decision.HoldMilliseconds;
                    if (decision.Turn != 0)
                        input.Apply(frame, new FishingAction(ActionKind.Move, decision.Turn), SafeMode, false);
                    if (decision.Stop)
                    {
                        Log(LogLevel.Warning, "钓鱼", $"{decision.Phase}，已停止巡线");
                        patrol = null;
                        PauseCoastPatrol();
                        detector.ResetMotion();
                        previousCoastAction = default;
                        searchCooldown = now + TimeSpan.FromSeconds(30);
                        if (useCoast && !SafeMode)
                        {
                            var start = now;
                            if (options.BackOffOnCooldown)
                            {
                                backOffUntil = now + CooldownBackOff.Duration;
                                start = backOffUntil;
                                Log(LogLevel.Normal, "钓鱼",
                                    $"冷却时后退 {CooldownBackOff.Duration.TotalSeconds:0.#} 秒脱离当前位置");
                            }
                            if (coastOptions.PushToSea)
                            {
                                seaPushStart = start;
                                seaPushUntil = start + SeaPush.Duration;
                                Log(LogLevel.Normal, "钓鱼",
                                    $"冷却时节拍点按 W+{(lastPatrolSide == MovementKeys.Left ? "A" : "D")} " +
                                    $"{SeaPush.Duration.TotalSeconds:0.#} 秒向海贴近");
                            }
                        }
                    }
                    // 只在真的在按方向键巡路时奔跑：站着确认海岸、绕码头、停手看鱼都不按。
                    SetSprint(options.Sprint && !decision.Stop && decision.Keys != MovementKeys.None &&
                        !decision.DockDetour, frame, snapshot);
                    SetPhase(ModuleId.Fishing, decision.Phase);
                }
                else if (patrol is not null || coastPatrolActive)
                {
                    var stopReason = !needPatrol
                        ? frameStage == FishingStage.Search ? "检测冷却中" : "已离开找鱼阶段"
                        : !snapshot.LineReady ? "巡线模型未就绪" : "已检测到目标";
                    Log(LogLevel.Normal, "钓鱼",
                        $"停止{(useCoast ? "海岸巡逻" : "白线巡线")}（{stopReason}）");
                    patrol = null;
                    PauseCoastPatrol();
                    detector.ResetMotion();
                    previousCoastAction = default;
                    ReleasePatrolMovement();
                    input.ReleaseSprint();
                    sprintPressedAt = 0;
                }
                else
                {
                    input.ReleaseSprint();
                    sprintPressedAt = 0;
                }

                // 停线冷却：先按设置的时长按住 S 往后退，再节拍点按 W+侧向键向海贴近；到点立刻松键。
                if (backOffUntil != TimeSpan.Zero)
                {
                    if (now < backOffUntil)
                    {
                        input.SetMovement(frame, MovementKeys.Back, SafeMode);
                        SetPhase(ModuleId.Fishing, "冷却：后退脱离");
                    }
                    else
                    {
                        backOffUntil = TimeSpan.Zero;
                        input.SetMovement(frame, MovementKeys.None, SafeMode);
                    }
                }
                else if (seaPushUntil != TimeSpan.Zero)
                {
                    if (now < seaPushUntil)
                    {
                        var pushKeys = SeaPush.Keys(lastPatrolSide, now - seaPushStart);
                        input.SetMovement(frame, pushKeys, SafeMode);
                        if (pushKeys != MovementKeys.None)
                            SetPhase(ModuleId.Fishing, "冷却：向海贴近");
                    }
                    else
                    {
                        seaPushUntil = TimeSpan.Zero;
                        input.SetMovement(frame, MovementKeys.None, SafeMode);
                    }
                }

                var stage = cycle.Stage;
                if (stage != FishingStage.Reel)
                    loggedNewCatchCue = null;
                var biteRecognitionElapsed = snapshot.BiteRecognitionElapsed;
                // 拖漂阶段可能已重新选定目标鱼，状态机必须看到筛选后的坐标。
                var observed = snapshot.Observation with
                {
                    Fish = fishPosition,
                    Float = floatPosition,
                    FishTarget = detections.SelectedFish
                };
                var biteDetectedAt = observed.Bite ? snapshot.CapturedAt : (long?)null;
                cancellationToken.ThrowIfCancellationRequested();
                var activeCapture = capture.Latest;
                if (activeCapture.Frame is not { } active ||
                    active.Window != frame.Window || active.ProcessId != frame.ProcessId)
                {
                    ReleaseFishingInput();
                    if (PauseForTransientCaptureGap(activeCapture))
                    {
                        await Task.Delay(40, cancellationToken);
                        continue;
                    }

                    ResetCycle();
                    continue;
                }
                if (showPreview)
                    FishingPreview = new(frame, detections, patrolPreview, direction, coastObservation?.Heading,
                        radius, Environment.TickCount64, searchRegion, patrolDecision);
                now = clock.Elapsed;
                if (runLog is not null && runLog.ObserveRedLine(stage, observed.RedLine))
                    Log(LogLevel.Normal, "钓鱼", "检测到红线");
                if (runLog is not null && stage == FishingStage.Reel &&
                    observed.NewCatchCue is { } cue && loggedNewCatchCue is null)
                {
                    loggedNewCatchCue = cue;
                    Log(LogLevel.Normal, "钓鱼", $"新收获对话模板命中：{cue}，开始点击识别区域");
                }
                FishingAction[] actions = navigationTabPaused ? [] : cycle.Tick(observed, now);
                var transition = navigationTabPaused ? null : cycle.LastTransition;

                if (stage == FishingStage.Align && cycle.Stage == FishingStage.Cast)
                {
                    var targets = FishSchoolGrouping.CollapseToTargets(detections.FishCandidates ?? [],
                        options.FishSchoolMinimumCount, options.FishSchoolCenterDistancePixels);
                    castTarget.Select(targets, now, allowSwitch: false);
                    castWindow = (frame.Window, frame.ProcessId);
                }
                if (stage is (FishingStage.Cast or FishingStage.Drag) &&
                    cycle.Stage is not (FishingStage.Cast or FishingStage.Drag))
                {
                    castTarget.Reset();
                    castWindow = default;
                }
                TimeSpan? bitePressElapsed = null;
                if (transition is { Reason: FishingTransitionReason.BiteDetected } &&
                    biteDetectedAt is { } detectedAt && actions.Length == 1 &&
                    actions[0].Kind == ActionKind.PressLeft)
                {
                    input.Apply(frame, actions[0], SafeMode, BackgroundReel);
                    bitePressElapsed = Stopwatch.GetElapsedTime(detectedAt);
                    actions = [];
                }
                UpdateCaptureDelay(cycle.Stage);
                if (stage != FishingStage.Search && cycle.Stage == FishingStage.Search)
                {
                    nextBiteScan = now + TimeSpan.FromSeconds(2);
                    searchCooldown = now + searchDelay;
                }
                if (stage == FishingStage.Search && cycle.Stage == FishingStage.Reel)
                {
                    ReleasePatrolMovement();
                    patrol = null;
                    PauseCoastPatrol();
                    detector.ResetMotion();
                    previousCoastAction = default;
                }
                isReeling = cycle.Stage is FishingStage.Bite or FishingStage.Reel;
                var phase = cycle.Stage switch
                {
                    FishingStage.Search when navigationTabPaused => "等待 Tab 恢复",
                    FishingStage.Search when patrol is not null || coastPatrolActive => phases.GetValueOrDefault(ModuleId.Fishing, "寻路"),
                    FishingStage.Search when options.AutoFind => "找鱼",
                    FishingStage.Search when options.Reel => "等待咬钩",
                    FishingStage.Search when options.AutoPatrol => "等待寻路",
                    FishingStage.Search => "待命",
                    FishingStage.Align => "调整视角",
                    FishingStage.Cast => "抛竿",
                    FishingStage.Drag => "拖动水漂",
                    FishingStage.Bite => "等待咬钩",
                    _ => observed.LowStamina ? "等待体力恢复" : "收线"
                };
                SetPhase(ModuleId.Fishing, phase);
                if (runLog is not null && transition is { } loggedTransition)
                    LogFishingTransition(loggedTransition, phase, biteRecognitionElapsed, bitePressElapsed);
                if (cycle.Stage == FishingStage.Align)
                {
                    if (stage != FishingStage.Align)
                        alignEnteredAt = now;
                    if (now >= nextAlignDiagnostic)
                    {
                        nextAlignDiagnostic = now + TimeSpan.FromSeconds(2);
                        var target = observed.Fish;
                        var percent = target is { } located ? located.X / 19.2 : double.NaN;
                        var inRange = target is { } sample &&
                            (sample.X / 19.2 >= options.LeftStart && sample.X / 19.2 <= options.LeftEnd ||
                             sample.X / 19.2 >= options.RightStart && sample.X / 19.2 <= options.RightEnd);
                        var stalled = now - alignEnteredAt;
                        Log(stalled > TimeSpan.FromSeconds(3) ? LogLevel.Warning : LogLevel.Normal, "钓鱼",
                            $"调整视角｜停留 {stalled.TotalSeconds:F1}s｜" +
                            $"鱼 {(target is { } found ? $"x={found.X:F0} 位置={percent:F1}%" : "未检出")}｜" +
                            $"到位区间 {options.LeftStart}-{options.LeftEnd}/{options.RightStart}-{options.RightEnd}｜" +
                            $"居中={(cycle.IsCentered ? "是" : "否")} 区间内={(inRange ? "是" : "否")}｜" +
                            $"到位计时 {(cycle.AlignmentReadySince is { } ready ? $"{(now - ready).TotalMilliseconds:F0}ms" : "无")}");
                    }
                }
                else
                {
                    nextAlignDiagnostic = TimeSpan.Zero;
                    if (cycle.Stage == FishingStage.Search && options.AutoFind && now >= nextSearchDiagnostic)
                    {
                        nextSearchDiagnostic = now + TimeSpan.FromSeconds(2);
                        var area = searchRegion is { } region
                            ? $"{region.X},{region.Y} {region.Width}x{region.Height}"
                            : "未检测";
                        var samples = cycle.SearchWindowSamples;
                        var hits = cycle.SearchWindowHits;
                        var hitRate = samples == 0 ? 0 : hits * 100 / samples;
                        var span = cycle.SearchWindowSpan(now);
                        var spread = cycle.SearchHitSpread;
                        var find = options.Find ?? new();
                        var blocking = observed.Fish is null
                            ? "当前帧无目标"
                            : hits < 2
                                ? $"命中 {hits} 帧，需≥2"
                                : hits * 2 < samples
                                    ? $"命中率 {hitRate}%，需≥50%"
                                    : span < TimeSpan.FromMilliseconds(400)
                                        ? $"观察 {span.TotalMilliseconds:F0}ms，需≥400ms"
                                        : spread > 150
                                            ? $"命中点跳动 {spread:F0}px，需≤150px"
                                            : "条件已满足";
                        var patrolState = patrol is not null || coastPatrolActive
                            ? "进行中"
                            : !needPatrol && searchCooldown > now
                                ? $"冷却{(searchCooldown - now).TotalSeconds:F0}s"
                                : !snapshot.LineReady ? "模型未就绪" : "未启用";
                        var (sightingSamples, sightingHits) = cycle.SightingWindowCounts(now);
                        var sightingRate = sightingSamples == 0 ? 0 : sightingHits * 100 / sightingSamples;
                        var sighting = fishSighted
                            ? $"已看到鱼(停巡线) {sightingHits}/{sightingSamples}"
                            : $"{find.SightingWindowMilliseconds}ms 内 {sightingHits}/{sightingSamples}" +
                            $"({sightingRate}%)，需≥{find.SightingHitPercent}%";
                        Log(LogLevel.Normal, "钓鱼",
                            $"找鱼｜检测区 {area}｜" +
                            $"目标 {(observed.Fish is { } seed ? $"x={seed.X:F0} y={seed.Y:F0}" : "未检出")}｜" +
                            $"1秒采样 {samples}帧(跨度{span.TotalMilliseconds:F0}ms) 跳动{spread:F0}px｜{blocking}｜" +
                            $"巡线 {patrolState}｜停巡线 {sighting}");
                    }
                }
                // 红线消失后重置循环，下次红线出现时重新从“松手等 interval”开始。
                if (!observed.RedLine)
                    redLineClicking = false;
                foreach (var action in actions)
                {
                    if (action.Kind == ActionKind.ClickLeft)
                    {
                        if (action.ReelOnly)
                        {
                            // 红线循环：出现后先松手等 interval，再按下 hold，松开后重新等 interval。
                            // 首次出现同样要走这段等待，不在第一帧就点。
                            if (!redLineClicking)
                            {
                                redLineClicking = true;
                                redLineAllowedAt = now + TimeSpan.FromMilliseconds(redLineClickIntervalMilliseconds);
                            }
                            if (now < redLineAllowedAt)
                                continue;
                        }
                        if (action.X > 1)
                            await Task.Delay(30, cancellationToken);
                        var clickAttempted = false;
                        for (var click = 0; click < Math.Max(1, action.X); click++)
                        {
                            if (click != 0)
                                await Task.Delay(redLineClickIntervalMilliseconds, cancellationToken);
                            cancellationToken.ThrowIfCancellationRequested();
                            if (capture.Latest.Frame is not { } clickFrame || clickFrame.Window != frame.Window ||
                                clickFrame.ProcessId != frame.ProcessId)
                                break;
                            input.Apply(frame, action with { Kind = ActionKind.PressLeft }, SafeMode, BackgroundReel);
                            clickAttempted = true;
                            try { await Task.Delay(redLineClickHoldMilliseconds, cancellationToken); }
                            finally { input.ReleaseMouse(); }
                        }
                        // 从这一组松开的那一刻起，重新等待 interval 才允许下一次按下。
                        if (action.ReelOnly && clickAttempted)
                            redLineAllowedAt = clock.Elapsed + TimeSpan.FromMilliseconds(redLineClickIntervalMilliseconds);
                    }
                    else if (action.Kind == ActionKind.ClickNewCatchRegion)
                    {
                        if (now < nextNewCatchClick || SafeMode)
                            continue;
                        if (capture.Latest.Frame is not { } clickFrame || clickFrame.Window != frame.Window ||
                            clickFrame.ProcessId != frame.ProcessId)
                            continue;

                        input.ClickRegion(frame, FishingVision.NewCatchRegion, SafeMode,
                            backgroundClick: action.ReelOnly && BackgroundReel);
                        nextNewCatchClick = clock.Elapsed +
                            TimeSpan.FromMilliseconds(NextNewCatchClickIntervalMilliseconds());
                    }
                    else if (action.Kind == ActionKind.Forward)
                    {
                        input.Apply(frame, action, SafeMode, BackgroundReel);
                        try { await Task.Delay(options.ForwardMilliseconds, cancellationToken); }
                        finally { input.ReleaseForward(); }
                    }
                    else
                    {
                        var adjusted = action.Kind == ActionKind.Move ? action with
                        {
                            X = (int)Math.Clamp(action.X * options.MouseScaleX, -1000, 1000),
                            Y = (int)Math.Clamp(action.Y * options.MouseScaleY, -1000, 1000)
                        } : action;
                        input.Apply(frame, adjusted, SafeMode, BackgroundReel);
                    }
                }
            }
        }
        finally
        {
            capture.SetFrameDelay(DefaultFishingFrameDelay);
            FishingPreview = null;
            ReleaseFishingInput();
        }
    }

    private string FishingStartMessage()
    {
        var options = FishingOptions;
        var steps = new List<string>(5);
        if (options.AutoPatrol)
            steps.Add(options.PatrolMethod == PatrolMethod.Coastline ? "海岸环行" : "白线巡线");
        if (options.AutoPatrol && options.Sprint) steps.Add("奔跑");
        if (options.AutoFind) steps.Add("找鱼");
        if (options.Cast) steps.Add("抛竿");
        if (options.Reel) steps.Add("收线");
        if (options.Stamina) steps.Add("体力检测");
        return $"已启动｜模板：{SelectedFishingTemplate ?? "未选择"}｜安全模式：{(SafeMode ? "开启" : "关闭")}" +
            $"｜启用项：{(steps.Count == 0 ? "无" : string.Join(" - ", steps))}";
    }

    private void LogFishingTransition(
        FishingTransition transition, string phase, TimeSpan? biteRecognitionElapsed = null,
        TimeSpan? bitePressElapsed = null)
    {
        var message = transition.Reason switch
        {
            FishingTransitionReason.FishLocated => "已稳定检测到目标，开始调整视角",
            FishingTransitionReason.FishLost => $"目标丢失，返回{phase}",
            FishingTransitionReason.DragFishLost => $"鱼消失时水漂仍在 1.5n 范围内，松手进入{phase}",
            FishingTransitionReason.DragFishLostTimeout => $"鱼消失超过 1.5 秒未恢复，松手返回{phase}",
            FishingTransitionReason.CastDisabled => $"抛竿未启用，返回{phase}",
            FishingTransitionReason.CastAligned => "目标已到位，进入抛竿阶段",
            FishingTransitionReason.FloatLocated => "已检测到水漂，进入拖漂阶段",
            FishingTransitionReason.FloatTimeout => "未检测到水漂，退回调整视角",
            FishingTransitionReason.FloatLost => $"水漂丢失，返回{phase}",
            FishingTransitionReason.DragUnverified or FishingTransitionReason.DragAligned =>
                $"拖漂阶段结束，进入{phase}",
            FishingTransitionReason.DragLimit => $"拖漂达到调整上限，返回{phase}",
            FishingTransitionReason.BiteDetected when biteRecognitionElapsed is { } recognition &&
                bitePressElapsed is { } press =>
                $"检测到咬钩，识别耗时{recognition.TotalMilliseconds:F0}ms，按键投递延迟{press.TotalMilliseconds:F1}ms，进入{phase}",
            FishingTransitionReason.BiteDetected when biteRecognitionElapsed is { } recognition =>
                $"检测到咬钩，识别耗时{recognition.TotalMilliseconds:F0}ms，进入{phase}",
            FishingTransitionReason.BiteDetected when bitePressElapsed is { } press =>
                $"检测到咬钩，按键投递延迟{press.TotalMilliseconds:F1}ms，进入{phase}",
            FishingTransitionReason.BiteDetected => $"检测到咬钩，进入{phase}",
            FishingTransitionReason.BiteTimeout => $"未检测到咬钩，返回{phase}",
            FishingTransitionReason.NewCatch => $"识别到新收获｜对话模板：{transition.Evidence ?? "未知"}｜返回{phase}",
            FishingTransitionReason.ToolVisible => "收线阶段结束",
            FishingTransitionReason.ReelTimeout => $"收线超时，返回{phase}｜未确认收获",
            _ => phase
        };
        var level = transition.Reason is FishingTransitionReason.FloatTimeout or FishingTransitionReason.DragLimit
            or FishingTransitionReason.DragFishLostTimeout or FishingTransitionReason.ReelTimeout
            ? LogLevel.Warning : LogLevel.Normal;
        Log(level, "钓鱼", message);
    }

    internal sealed class FishingRunLog
    {
        private bool redLineDetected;
        private string? stopReason;

        public bool ObserveRedLine(FishingStage stage, bool detected)
        {
            var currentDetection = stage == FishingStage.Reel && detected;
            var shouldLog = currentDetection && !redLineDetected;
            redLineDetected = currentDetection;
            return shouldLog;
        }

        public void SetStopReason(string reason) => stopReason = reason;

        public string Summary(string result) => stopReason ?? result;
    }

    private void CheckFishingInput(CapturedFrame? frame)
    {
        if (patrolMovementUntil != 0 && Environment.TickCount64 >= patrolMovementUntil)
            ReleasePatrolMovement();
        if (SafeMode || frame is null)
            ReleaseFishingInput();
        else if (!FishingInput.IsForeground(frame))
        {
            ReleasePatrolMovement();
            input.ReleaseSprint();
            if (!(isReeling && BackgroundReel))
                input.ReleaseMouse();
        }
    }

    private void ReleaseFishingInput()
    {
        patrolMovementUntil = 0;
        backOffUntil = TimeSpan.Zero;
        seaPushStart = seaPushUntil = TimeSpan.Zero;
        input.ReleaseAll();
        isReeling = false;
    }

    private void ReleasePatrolMovement()
    {
        patrolMovementUntil = 0;
        input.ReleaseForward();
    }

    private YoloModel OpenYoloModel(YoloModelKind kind, string model, Backend backend, CancellationToken cancellationToken)
    {
        var settings = this.ResolveYolo(kind, model, backend);
        return new(settings.Path, settings.Backend, settings.CacheDirectory, cancellationToken);
    }

    internal sealed class YoloRoute(WorkingSession session, YoloModelKind kind, CancellationToken cancellationToken) : IDisposable
    {
        private Task<YoloModel>? pending;
        private (string Model, Backend Backend)? requested;
        public (string Model, Backend Backend)? Current { get; private set; }
        public YoloModel? Model { get; private set; }

        public Exception? Poll(InferenceOptions options)
        {
            var choice = (options.Model, options.Backend);
            if (pending is { IsCompleted: true } loaded)
            {
                pending = null;
                if (requested != choice)
                {
                    DisposeResult(loaded);
                }
                else if (loaded.IsCompletedSuccessfully)
                {
                    Model?.Dispose();
                    Model = loaded.Result;
                    Current = choice;
                }
                else
                {
                    return loaded.Exception?.GetBaseException() ?? new TaskCanceledException(loaded);
                }
            }

            if (pending is null && Current != choice)
            {
                requested = choice;
                pending = Task.Run(() => session.OpenYoloModel(kind, choice.Model, choice.Backend, cancellationToken),
                    cancellationToken);
            }
            return null;
        }

        public void Dispose()
        {
            Model?.Dispose();
            if (pending is not null)
                _ = pending.ContinueWith(DisposeResult, TaskScheduler.Default);
        }

        private static void DisposeResult(Task<YoloModel> task)
        {
            if (task.IsCompletedSuccessfully)
                task.Result.Dispose();
            else
                _ = task.Exception;
        }
    }
}
