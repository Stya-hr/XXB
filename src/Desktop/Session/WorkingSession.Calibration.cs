using System.Diagnostics;
using System.IO;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;
using XXB.Windows.Inference;
using XXB.Windows.Input;

namespace XXB.Desktop.Session;

internal sealed partial class WorkingSession
{
    private CancellationTokenSource? calibrationSource;
    private (double? X, double? Y) calibrationResult;
    public bool CalibrationRunning => calibrationSource is not null;
    public bool CanApplyCalibration => !CalibrationRunning && (calibrationResult.X.HasValue || calibrationResult.Y.HasValue);
    public string CalibrationStatus { get; private set; } = "";

    public void SetCalibration(bool enabled)
    {
        if (!enabled)
        {
            if (calibrationSource is not null)
            {
                calibrationSource.Cancel();
                ReleaseFishingInput();
            }
            return;
        }
        if (CalibrationRunning || SafeMode || running.ContainsKey(ModuleId.Fishing))
            return;
        var source = new CancellationTokenSource();
        calibrationSource = source;
        calibrationResult = default;
        CalibrationStatus = "请切回已绑定的游戏窗口";
        UpdateCapture();
        Log(LogLevel.Normal, "校准", "开始测定拖漂系数");
        Notify();
        _ = CalibrateAsync(source);
    }

    public void ApplyCalibration()
    {
        if (!CanApplyCalibration || running.ContainsKey(ModuleId.Fishing))
            return;
        var options = settings.Fishing ?? new();
        var candidate = settings with
        {
            Fishing = options with
            {
                MouseScaleX = calibrationResult.X ?? options.MouseScaleX,
                MouseScaleY = calibrationResult.Y ?? options.MouseScaleY
            }
        };
        try
        {
            store.Write(SettingsFile, candidate);
            settings = candidate;
            calibrationResult = default;
            CalibrationStatus = "已应用测定结果";
            Log(LogLevel.Normal, "校准", CalibrationStatus);
            Notify();
        }
        catch (Exception error) when (IsConfigurationError(error))
        {
            Log(LogLevel.Error, "校准", error.Message);
        }
    }

    private async Task CalibrateAsync(CancellationTokenSource source)
    {
        var token = source.Token;
        var route = settings.Fish;
        var options = settings.Fishing ?? new();
        var modelPath = Path.Combine(AppContext.BaseDirectory, "assets", "fish",
            string.IsNullOrEmpty(route.Model) ? "best.onnx" : Path.GetFileName(route.Model));
        CapturedFrame? target = null;
        long previousSequence = 0;
        try
        {
            using var model = await Task.Run(() => new YoloModel(modelPath, route.Backend == Backend.DirectML), token);
            var wait = Stopwatch.StartNew();
            while (wait.Elapsed < TimeSpan.FromSeconds(12))
            {
                token.ThrowIfCancellationRequested();
                if (capture.Latest.Frame is { } current && FishingInput.IsForeground(current))
                {
                    target = current;
                    break;
                }
                await Task.Delay(100, token);
            }
            await Task.Delay(350, token);
            input.Apply(ActiveFrame(), new FishingAction(ActionKind.PressLeft), SafeMode, false);
            if (!input.IsLeftHeld)
                throw new InvalidOperationException("未能按住左键。");
            CalibrationStatus = "正在采样";
            Notify();
            calibrationResult = await ScaleCalibration.MeasureAsync(async ct =>
            {
                var timeout = Stopwatch.StartNew();
                while (timeout.Elapsed < TimeSpan.FromSeconds(1))
                {
                    var frame = ActiveFrame();
                    if (frame.Sequence != previousSequence)
                    {
                        previousSequence = frame.Sequence;
                        return await Task.Run(() => model.Detect(frame, route.Threshold / 100f,
                            options.FloatThreshold / 100f, options.AlternateFloatThreshold / 100f), ct);
                    }
                    await Task.Delay(20, ct);
                }
                throw new InvalidOperationException("校准期间没有新画面。");
            }, (x, y) => input.Apply(ActiveFrame(), new FishingAction(ActionKind.Move, x, y), SafeMode, false), token);
            _ = ActiveFrame();
            CalibrationStatus = calibrationResult is (null, null)
                ? "没有有效样本" : $"建议系数 X {calibrationResult.X?.ToString("F2") ?? "无"}，Y {calibrationResult.Y?.ToString("F2") ?? "无"}";
            Log(calibrationResult is (null, null) ? LogLevel.Warning : LogLevel.Normal, "校准", CalibrationStatus);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            calibrationResult = default;
            CalibrationStatus = "已取消校准";
            Log(LogLevel.Normal, "校准", CalibrationStatus);
        }
        catch (Exception error)
        {
            calibrationResult = default;
            CalibrationStatus = error.Message;
            Log(LogLevel.Warning, "校准", error.Message);
        }
        finally
        {
            ReleaseFishingInput();
            calibrationSource = null;
            source.Dispose();
            UpdateCapture();
            Notify();
        }

        CapturedFrame ActiveFrame()
        {
            token.ThrowIfCancellationRequested();
            if (SafeMode || target is null || capture.Latest.Frame is not { } frame ||
                frame.Window != target.Window || frame.ProcessId != target.ProcessId || !FishingInput.IsForeground(frame))
                throw new InvalidOperationException("校准需要已绑定窗口持续处于前台。");
            return frame;
        }
    }
}
