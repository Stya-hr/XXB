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
    private const float DragFishDetectionThreshold = .30f;
    private readonly FishingInput input = new();
    private long patrolMovementUntil;
    private bool isReeling;

    internal static int NextNewCatchClickIntervalMilliseconds() => Random.Shared.Next(200, 601);

    internal static bool ShouldWaitForFishingWindow(bool safeMode, bool isForeground, bool backgroundReel) =>
        !safeMode && !isForeground && !backgroundReel;

    private async Task RunFishingAsync(CancellationToken cancellationToken, FishingRunLog? runLog = null)
    {
        var options = settings.Fishing ?? new();
        using var fish = options.AutoFind ? new YoloRoute(this, YoloModelKind.Fish, cancellationToken) : null;
        using var vision = options.Reel || options.Stamina || options.AutoFind
            ? new FishingVision(Path.Combine(AppContext.BaseDirectory, "assets", "templates"),
                options.ReelVision, options.Reel, store.DataDirectory,
                Path.Combine(AppContext.BaseDirectory, "assets", "ocr"),
                tabDetectionEnabled: options.AutoFind)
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
        WhiteLinePatrol? patrol = null;
        CoastlinePatrol? coast = null;
        var coastPatrolActive = false;
        CoastlineDecision previousCoastAction = default;
        var clock = Stopwatch.StartNew();
        var tabGate = new FishingTabGate();
        var tabGateArmed = options.AutoFind && options.Cast;
        var tabGateClickPending = false;
        var lastTabGateResult = (FishingTabGateResult?)null;
        var lastTabVisible = (bool?)null;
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
        long sequence = 0;
        string? loggedNewCatchCue = null;
        var nextNewCatchClick = TimeSpan.Zero;
        var redLineClickHoldMilliseconds = Math.Clamp(options.ReelVision.RedLineClickHoldMilliseconds,
            ReelVisionOptions.MinimumRedLineClickTimingMilliseconds, ReelVisionOptions.MaximumRedLineClickTimingMilliseconds);
        var redLineClickIntervalMilliseconds = Math.Clamp(options.ReelVision.RedLineClickIntervalMilliseconds,
            ReelVisionOptions.MinimumRedLineClickTimingMilliseconds, ReelVisionOptions.MaximumRedLineClickTimingMilliseconds);
        var currentCaptureDelay = DefaultFishingFrameDelay;
        capture.SetFrameDelay(currentCaptureDelay);
        void ArmTabGate()
        {
            tabGate.Reset();
            tabGateArmed = options.AutoFind && options.Cast;
            lastTabGateResult = null;
            lastTabVisible = null;
        }
        void ResetCycle()
        {
            cycle.Reset(clock.Elapsed);
            castTarget.Reset();
            castWindow = default;
            ArmTabGate();
        }
        void PauseCoastPatrol()
        {
            coast?.ResetNavigation();
            coastPatrolActive = false;
        }
        void StopForTabGate(bool clickUnavailable = false)
        {
            var clickBlock = SafeMode ? "安全模式已开启" : "目标窗口未处于前台";
            var reason = clickUnavailable
                ? $"抛竿前未检测到右下角 Tab，{clickBlock}，无法点击左键，已停止钓鱼模块"
                : "抛竿前连续 1 秒未检测到右下角 Tab，左键点击后等待 2 秒仍未出现，已停止钓鱼模块";
            runLog?.SetStopReason(reason);
            Log(LogLevel.Warning, "钓鱼", reason);
            SetModuleRunning(ModuleId.Fishing, false);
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
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                UpdateCaptureDelay(cycle.Stage);
                var frameStage = cycle.Stage;
                var needsFishDetection = frameStage is FishingStage.Search or FishingStage.Align or
                    FishingStage.Cast or FishingStage.Drag;
                if (needsFishDetection && fish is not null)
                    UpdateRoute(fish, InferenceTask.Detection);
                var needPatrol = options.AutoPatrol && frameStage == FishingStage.Search &&
                    clock.Elapsed >= searchCooldown;
                if (needPatrol)
                    UpdateRoute(line, InferenceTask.LineSegmentation, useCoast ? coastOptions.Model ?? "" : null);

                var snapshot = capture.Latest;
                if (snapshot.Frame is not { } frame || frame.Sequence == sequence)
                {
                    if (snapshot.Frame is null)
                    {
                        FishingPreview = null;
                        ReleaseFishingInput();
                        patrol = null;
                        PauseCoastPatrol();
                        coastMotion?.Reset();
                        previousCoastAction = default;
                        ResetCycle();
                        SetPhase(ModuleId.Fishing, snapshot.Reason ?? "等待画面");
                    }
                    await Task.Delay(40, cancellationToken);
                    continue;
                }
                if (ShouldWaitForFishingWindow(SafeMode, FishingInput.IsForeground(frame), BackgroundReel))
                {
                    FishingPreview = null;
                    ReleaseFishingInput();
                    patrol = null;
                    PauseCoastPatrol();
                    coastMotion?.Reset();
                    previousCoastAction = default;
                    ResetCycle();
                    SetPhase(ModuleId.Fishing, "等待目标窗口回到前台");
                    await Task.Delay(100, cancellationToken);
                    continue;
                }

                sequence = frame.Sequence;
                if (frameStage is (FishingStage.Cast or FishingStage.Drag) &&
                    castWindow != (frame.Window, frame.ProcessId))
                {
                    ReleaseFishingInput();
                    ResetCycle();
                    continue;
                }
                var threshold = GetInference(InferenceTask.LineSegmentation).Threshold / 100f;
                var lineModel = line.Model;
                var radius = patrol?.Radius ?? lineOptions.OuterRadius;
                var showPreview = PreviewVisible;
                var patrolPreview = showPreview && needPatrol ? new PatrolPreview() : null;
                var lineTask = needPatrol && !useCoast && lineModel is not null
                    ? Task.Run(() => lineModel.FindWhiteLine(frame, threshold, lineOptions, radius, patrolPreview), cancellationToken)
                    : Task.FromResult<WhiteLineSample?>(null);
                var tracking = SafeMode ? null : coastMotion;
                var motionTime = clock.Elapsed;
                if (tracking is null)
                    coastMotion?.Reset();
                var lastAction = patrolMovementUntil == 0 ? default : previousCoastAction;
                var coastTask = needPatrol && useCoast && lineModel is not null
                    ? Task.Run<CoastlineObservation?>(() => lineModel.ObserveCoastline(frame, lineOptions, coastOptions,
                        tracking, motionTime, lastAction, patrolPreview), cancellationToken)
                    : Task.FromResult<CoastlineObservation?>(null);
                WindowRegion? searchRegion = null;
                Task<FishingDetections> fishTask;
                if (!needsFishDetection || fish?.Model is not { } fishModel)
                {
                    fishTask = Task.FromResult(default(FishingDetections));
                }
                else
                {
                    var confidence = GetInference(InferenceTask.Detection).Threshold / 100f;
                    var fishThreshold = frameStage == FishingStage.Drag
                        ? Math.Min(confidence, DragFishDetectionThreshold)
                        : confidence;
                    var patrolMode = needPatrol && (patrol is not null || coast is not null);
                    searchRegion = findOptions.Region(patrolMode);
                    if (lastPatrolMode != patrolMode)
                    {
                        lastPatrolMode = patrolMode;
                        var region = searchRegion.Value;
                        Log(LogLevel.Normal, "钓鱼",
                            $"鱼检测区域切换为{(patrolMode ? "寻路带" : "全屏")}｜" +
                            $"{region.X},{region.Y} {region.Width}x{region.Height}");
                    }
                    fishTask = Task.Run(() => fishModel.DetectDetailed(frame, fishThreshold,
                        options.FloatThreshold / 100f, options.AlternateFloatThreshold / 100f,
                        showPreview, searchRegion, findOptions.OverlapThreshold,
                        includeFishCandidates: frameStage is FishingStage.Align or FishingStage.Cast or FishingStage.Drag),
                        cancellationToken);
                }
                await Task.WhenAll(lineTask, fishTask, coastTask);
                cancellationToken.ThrowIfCancellationRequested();
                if (capture.Latest.Frame is not { } current || current.Window != frame.Window ||
                    current.ProcessId != frame.ProcessId)
                {
                    ReleaseFishingInput();
                    coastMotion?.Reset();
                    previousCoastAction = default;
                    ResetCycle();
                    continue;
                }
                var now = clock.Elapsed;
                var detections = fishTask.Result;
                var floatPosition = detections.Float;
                if (frameStage is FishingStage.Cast or FishingStage.Drag)
                {
                    var allowSwitch = frameStage == FishingStage.Drag &&
                        floatPosition.HasValue && !cycle.IsDragArrivalPending;
                    var selected = castTarget.Select(detections.FishCandidates ?? [], now, allowSwitch,
                        point => cycle.IsAtDragArrival(point, floatPosition));
                    detections = detections with { Fish = selected };
                    if (castTarget.LastSwitch is { } change)
                        Log(LogLevel.Normal, "钓鱼",
                            $"拖漂换鱼｜原鱼 {change.PreviousScore:F2} → 新鱼 {change.NewScore:F2}｜持续领先 {change.LeadTime.TotalMilliseconds:F0} ms");
                }
                var fishPosition = detections.Fish;
                if (cycle.Stage == FishingStage.Search && fishPosition.HasValue)
                    searchCooldown = now + searchDelay;
                var direction = lineTask.Result;
                if (PreviewVisible && showPreview)
                    FishingPreview = new(frame, detections, patrolPreview, direction, coastTask.Result?.Heading,
                        radius, Environment.TickCount64, searchRegion);
                if (needPatrol && lineModel is not null && fishPosition is null)
                {
                    CoastlineDecision decision;
                    if (coastTask.Result is { } observation)
                    {
                        coast ??= new CoastlinePatrol(coastOptions);
                        coastPatrolActive = true;
                        decision = coast.Update(observation, now, SafeMode);
                        if (decision.DirectionChanged)
                            Log(LogLevel.Normal, "钓鱼", decision.Phase);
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
                    patrolMovementUntil = SafeMode || decision.Keys == MovementKeys.None
                        ? 0 : Environment.TickCount64 + decision.HoldMilliseconds;
                    if (decision.Turn != 0)
                        input.Apply(frame, new FishingAction(ActionKind.Move, decision.Turn), SafeMode, false);
                    if (decision.Stop)
                    {
                        Log(LogLevel.Warning, "钓鱼", $"{decision.Phase}，已停止巡线");
                        patrol = null;
                        PauseCoastPatrol();
                        coastMotion?.Reset();
                        previousCoastAction = default;
                        searchCooldown = now + TimeSpan.FromSeconds(30);
                    }
                    SetPhase(ModuleId.Fishing, decision.Phase);
                }
                else if (patrol is not null || coastPatrolActive)
                {
                    var stopReason = !needPatrol
                        ? frameStage == FishingStage.Search ? "检测冷却中" : "已离开找鱼阶段"
                        : lineModel is null ? "巡线模型未就绪" : "已检测到目标";
                    Log(LogLevel.Normal, "钓鱼",
                        $"停止{(useCoast ? "海岸巡逻" : "白线巡线")}（{stopReason}）");
                    patrol = null;
                    PauseCoastPatrol();
                    coastMotion?.Reset();
                    previousCoastAction = default;
                    ReleasePatrolMovement();
                }

                var stage = cycle.Stage;
                if (stage != FishingStage.Reel)
                    loggedNewCatchCue = null;
                var listen = options.Reel && stage == FishingStage.Search && now >= nextBiteScan;
                if (listen)
                    nextBiteScan = now + TimeSpan.FromMilliseconds(150);
                TimeSpan? biteRecognitionElapsed = null;
                var observed = vision is null
                    ? new FishingFrame(fishPosition, floatPosition, false, false, false)
                    : await Task.Run(() =>
                    {
                        if (stage != FishingStage.Bite && !listen)
                            return vision.Observe(frame, stage, fishPosition, floatPosition, listen);

                        var startedAt = Stopwatch.GetTimestamp();
                        var result = vision.Observe(frame, stage, fishPosition, floatPosition, listen);
                        biteRecognitionElapsed = Stopwatch.GetElapsedTime(startedAt);
                        return result;
                    }, cancellationToken);
                var biteDetectedAt = observed.Bite ? Stopwatch.GetTimestamp() : (long?)null;
                cancellationToken.ThrowIfCancellationRequested();
                if (capture.Latest.Frame is not { } active || active.Window != frame.Window || active.ProcessId != frame.ProcessId)
                {
                    ReleaseFishingInput();
                    ResetCycle();
                    continue;
                }
                var tabGateBlocksCycle = false;
                if (tabGateArmed && (tabGate.IsActive || cycle.IsReadyToCast(observed.Fish, clock.Elapsed)))
                {
                    var gateNow = clock.Elapsed;
                    bool? tabVisibleForFrame = null;
                    if (tabGate.NeedsObservation(gateNow))
                    {
                        tabVisibleForFrame = await Task.Run(() => vision!.DetectTool(frame), cancellationToken);
                        if (lastTabVisible != tabVisibleForFrame)
                        {
                            lastTabVisible = tabVisibleForFrame;
                            Log(LogLevel.Normal, "钓鱼",
                                $"抛竿前 Tab 检查｜区域 {FishingVision.ToolLabelRegion.X}," +
                                $"{FishingVision.ToolLabelRegion.Y} " +
                                $"{FishingVision.ToolLabelRegion.Width}x{FishingVision.ToolLabelRegion.Height}｜" +
                                $"识别为{(tabVisibleForFrame == true ? "可见" : "未出现")}");
                        }
                    }

                    var gateResult = tabGate.Observe(tabVisibleForFrame == true, clock.Elapsed);
                    if (lastTabGateResult != gateResult)
                    {
                        lastTabGateResult = gateResult;
                        var message = gateResult switch
                        {
                            FishingTabGateResult.Waiting when tabGateClickPending =>
                                "Tab 门禁：已点击左键，等待 2 秒复查（抛竿阶段暂停推进）",
                            FishingTabGateResult.Waiting =>
                                "Tab 门禁：等待 Tab 出现（抛竿阶段暂停推进）",
                            FishingTabGateResult.ClickLeft =>
                                "Tab 门禁：连续 1 秒未见 Tab，请求点击左键",
                            FishingTabGateResult.Passed =>
                                "Tab 门禁：通过，放行抛竿阶段",
                            _ => "Tab 门禁：点击后 2 秒仍未出现 Tab"
                        };
                        Log(gateResult is FishingTabGateResult.TimedOut or FishingTabGateResult.ClickLeft
                            ? LogLevel.Warning : LogLevel.Normal, "钓鱼", message);
                    }

                    switch (gateResult)
                    {
                        case FishingTabGateResult.Waiting:
                            tabGateBlocksCycle = true;
                            break;
                        case FishingTabGateResult.ClickLeft:
                            if (SafeMode || !FishingInput.IsForeground(frame))
                            {
                                StopForTabGate(clickUnavailable: true);
                                cancellationToken.ThrowIfCancellationRequested();
                            }
                            tabGateBlocksCycle = true;
                            tabGateClickPending = true;
                            break;
                        case FishingTabGateResult.Passed:
                            tabGate.Reset();
                            tabGateArmed = false;
                            break;
                        case FishingTabGateResult.TimedOut:
                            StopForTabGate();
                            cancellationToken.ThrowIfCancellationRequested();
                            break;
                    }
                }
                now = clock.Elapsed;
                if (runLog is not null && runLog.ObserveRedLine(stage, observed.RedLine))
                    Log(LogLevel.Normal, "钓鱼", "检测到红线");
                if (runLog is not null && stage == FishingStage.Reel &&
                    observed.NewCatchCue is { } cue && loggedNewCatchCue is null)
                {
                    loggedNewCatchCue = cue;
                    Log(LogLevel.Normal, "钓鱼", $"新收获对话首段匹配标记：{cue}，开始点击识别区域");
                }
                FishingTransition? transition = null;
                var actions = tabGateBlocksCycle ? Array.Empty<FishingAction>() : cycle.Tick(observed, now);
                if (!tabGateBlocksCycle)
                    transition = cycle.LastTransition;
                if (tabGateClickPending)
                    actions = [.. actions, new(ActionKind.ClickLeft)];

                if (stage == FishingStage.Align && cycle.Stage == FishingStage.Cast)
                {
                    castTarget.Select(detections.FishCandidates ?? [], now, allowSwitch: false);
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
                    ArmTabGate();
                }
                if (stage == FishingStage.Cast && cycle.Stage == FishingStage.Align &&
                    transition is { Reason: FishingTransitionReason.FloatTimeout })
                    ArmTabGate();
                if (stage == FishingStage.Search && cycle.Stage == FishingStage.Reel)
                {
                    ReleasePatrolMovement();
                    patrol = null;
                    PauseCoastPatrol();
                    coastMotion?.Reset();
                    previousCoastAction = default;
                }
                isReeling = cycle.Stage is FishingStage.Bite or FishingStage.Reel;
                var phase = cycle.Stage switch
                {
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
                        var gate = tabGateArmed
                            ? tabGate.IsActive ? "进行中" : "待触发"
                            : "未启用";
                        Log(stalled > TimeSpan.FromSeconds(3) ? LogLevel.Warning : LogLevel.Normal, "钓鱼",
                            $"调整视角｜停留 {stalled.TotalSeconds:F1}s｜" +
                            $"鱼 {(target is { } found ? $"x={found.X:F0} 位置={percent:F1}%" : "未检出")}｜" +
                            $"到位区间 {options.LeftStart}-{options.LeftEnd}/{options.RightStart}-{options.RightEnd}｜" +
                            $"居中={(cycle.IsCentered ? "是" : "否")} 区间内={(inRange ? "是" : "否")}｜" +
                            $"到位计时 {(cycle.AlignmentReadySince is { } ready ? $"{(now - ready).TotalMilliseconds:F0}ms" : "无")}｜" +
                            $"Tab门禁 {gate}");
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
                        var blocking = observed.Fish is null
                            ? "当前帧无目标"
                            : samples < 5
                                ? $"窗口仅 {samples} 帧，需≥5"
                                : hits * 2 < samples
                                    ? $"命中率 {hitRate}%，需≥50%"
                                    : "条件已满足";
                        Log(LogLevel.Normal, "钓鱼",
                            $"找鱼｜检测区 {area}｜" +
                            $"目标 {(observed.Fish is { } seed ? $"x={seed.X:F0} y={seed.Y:F0}" : "未检出")}｜" +
                            $"1秒窗口 {samples}帧/{hits}中({hitRate}%)｜{blocking}｜" +
                            $"巡线 {(patrol is not null || coastPatrolActive ? "进行中" : "未启用")}");
                    }
                }
                // 红线消失后重置循环，下次红线出现时重新从“松手等 interval”开始。
                if (!observed.RedLine)
                    redLineClicking = false;
                foreach (var action in actions)
                {
                    if (action.Kind == ActionKind.ClickLeft)
                    {
                        if (tabGateClickPending && (SafeMode || !FishingInput.IsForeground(frame)))
                        {
                            StopForTabGate(clickUnavailable: true);
                            cancellationToken.ThrowIfCancellationRequested();
                        }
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
                            {
                                if (tabGateClickPending)
                                    tabGate.CancelClickRequest();
                                break;
                            }
                            input.Apply(frame, action with { Kind = ActionKind.PressLeft }, SafeMode, BackgroundReel);
                            clickAttempted = true;
                            var holdMilliseconds = tabGateClickPending ? 50 : redLineClickHoldMilliseconds;
                            try { await Task.Delay(holdMilliseconds, cancellationToken); }
                            finally { input.ReleaseMouse(); }
                        }
                        // 从这一组松开的那一刻起，重新等待 interval 才允许下一次按下。
                        if (action.ReelOnly && clickAttempted)
                            redLineAllowedAt = clock.Elapsed + TimeSpan.FromMilliseconds(redLineClickIntervalMilliseconds);
                        if (tabGateClickPending)
                        {
                            if (clickAttempted)
                                tabGate.MarkClickPerformed(clock.Elapsed);
                            else
                                tabGate.CancelClickRequest();
                            tabGateClickPending = false;
                        }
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
            FishingTransitionReason.DragFishLost => $"目标丢失，跳过找鱼，直接进入{phase}",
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
            FishingTransitionReason.NewCatch => $"识别到新收获｜首段匹配标记：{transition.Evidence ?? "未知"}｜返回{phase}",
            FishingTransitionReason.ToolVisible => "收线阶段结束",
            FishingTransitionReason.ReelTimeout => $"收线超时，返回{phase}｜未确认收获",
            _ => phase
        };
        var level = transition.Reason is FishingTransitionReason.FloatTimeout or FishingTransitionReason.DragLimit
            or FishingTransitionReason.ReelTimeout ? LogLevel.Warning : LogLevel.Normal;
        Log(level, "钓鱼", message);
    }

    internal sealed class FishingRunLog
    {
        private bool redLineDetected;
        private string? stopReason;

        public bool HasStopReason => stopReason is not null;

        public void SetStopReason(string reason) => stopReason = reason;

        public bool ObserveRedLine(FishingStage stage, bool detected)
        {
            var currentDetection = stage == FishingStage.Reel && detected;
            var shouldLog = currentDetection && !redLineDetected;
            redLineDetected = currentDetection;
            return shouldLog;
        }

        public string Summary(string result) => stopReason ?? result;
    }

    private void UpdateRoute(YoloRoute route, InferenceTask task, string? modelOverride = null)
    {
        var wanted = GetInference(task);
        var effective = modelOverride is null ? wanted : wanted with { Model = modelOverride };
        var taskName = task == InferenceTask.Detection ? "找鱼检测" : modelOverride is null ? "白线分割" : "海岸环行";
        var before = route.Current;
        if (route.Poll(effective) is not { } error)
        {
            if (before is not null && route.Current is { } active && active != before)
                Log(LogLevel.Normal, "推理", $"{taskName}已切换至 {active.Backend}");
            return;
        }
        if (route.Current is not { } previous)
            throw new InvalidOperationException($"{taskName}初始化失败：{error.Message}", error);
        SetInference(task, wanted with { Model = modelOverride is null ? previous.Model : wanted.Model, Backend = previous.Backend });
        Log(LogLevel.Error, "推理", $"{taskName}切换失败，已保留原会话：{error.Message}");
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
            if (!(isReeling && BackgroundReel))
                input.ReleaseMouse();
        }
    }

    private void ReleaseFishingInput()
    {
        patrolMovementUntil = 0;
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

    private sealed class YoloRoute(WorkingSession session, YoloModelKind kind, CancellationToken cancellationToken) : IDisposable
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
