using System.Diagnostics;
using XXB.Core.Abstractions;
using XXB.Core.Fishing;
using XXB.Windows.Inference;
using XXB.Windows.Input;

namespace XXB.Desktop.Session;

internal sealed record StaminaScanTiming(
    TimeSpan MonitoringInterval,
    TimeSpan ScanWindow,
    TimeSpan ScanInterval,
    TimeSpan RefillKeyDuration)
{
    internal static StaminaScanTiming Default { get; } = new(
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromMilliseconds(80));
}

internal sealed class StaminaScanWorker : IDisposable
{
    private const int DetectionHitThreshold = 2;

    private readonly CancellationTokenSource shutdown = new();
    private readonly Func<CapturedFrame?> latestFrame;
    private readonly Func<StaminaVisionOptions> getOptions;
    private readonly Func<bool> isSafeMode;
    private readonly Func<CapturedFrame, bool, bool> refill;
    private readonly Func<CapturedFrame, StaminaVisionOptions, bool> detectStamina;
    private readonly Action<bool>? onDetected;
    private readonly Action<Exception>? onError;
    private readonly StaminaScanTiming timing;
    private readonly FishingInput input = new();
    private readonly Thread thread;
    private int disposed;

    internal StaminaScanWorker(
        Func<CapturedFrame?> latestFrame,
        Func<StaminaVisionOptions> getOptions,
        Func<bool> isSafeMode,
        Func<CapturedFrame, bool, bool>? refill = null,
        Func<CapturedFrame, StaminaVisionOptions, bool>? detectStamina = null,
        Action<bool>? onDetected = null,
        Action<Exception>? onError = null,
        StaminaScanTiming? timing = null)
    {
        this.latestFrame = latestFrame ?? throw new ArgumentNullException(nameof(latestFrame));
        this.getOptions = getOptions ?? throw new ArgumentNullException(nameof(getOptions));
        this.isSafeMode = isSafeMode ?? throw new ArgumentNullException(nameof(isSafeMode));
        this.detectStamina = detectStamina ?? FishingVision.DetectStamina;
        this.onDetected = onDetected;
        this.onError = onError;
        this.timing = timing ?? StaminaScanTiming.Default;
        ValidateTiming(this.timing);
        this.refill = refill ?? RefillStamina;

        thread = new Thread(WorkLoop)
        {
            IsBackground = true,
            Name = "XXB stamina monitoring"
        };
        thread.Start();
    }

    internal bool IsThreadAlive => thread.IsAlive;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            thread.Join();
            return;
        }

        shutdown.Cancel();
        thread.Join();
        shutdown.Dispose();
    }

    private static void ValidateTiming(StaminaScanTiming value)
    {
        if (value.MonitoringInterval <= TimeSpan.Zero ||
            value.ScanWindow <= TimeSpan.Zero ||
            value.ScanInterval <= TimeSpan.Zero ||
            value.RefillKeyDuration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(value));
    }

    private void WorkLoop()
    {
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                var cycleStarted = Stopwatch.GetTimestamp();
                try
                {
                    if (Scan() is { } hit && !shutdown.IsCancellationRequested)
                    {
                        var current = latestFrame();
                        var sent = current is { } frame &&
                            frame.Window == hit.Window && frame.ProcessId == hit.ProcessId &&
                            refill(frame, isSafeMode());
                        onDetected?.Invoke(sent);
                    }
                }
                catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception error)
                {
                    ReportError(error);
                }

                var remaining = timing.MonitoringInterval - Stopwatch.GetElapsedTime(cycleStarted);
                if (remaining > TimeSpan.Zero && shutdown.Token.WaitHandle.WaitOne(remaining))
                    break;
            }
        }
        finally
        {
            input.ReleaseStamina();
        }
    }

    private CapturedFrame? Scan()
    {
        var started = Stopwatch.GetTimestamp();
        var options = getOptions();
        var lastSequence = -1L;
        var window = nint.Zero;
        uint processId = 0;
        var hits = 0;

        while (Stopwatch.GetElapsedTime(started) < timing.ScanWindow)
        {
            shutdown.Token.ThrowIfCancellationRequested();
            if (latestFrame() is { } frame && frame.Window != nint.Zero && frame.ProcessId != 0)
            {
                if (frame.Window != window || frame.ProcessId != processId)
                {
                    window = frame.Window;
                    processId = frame.ProcessId;
                    lastSequence = -1;
                    hits = 0;
                }

                if (frame.Sequence != lastSequence)
                {
                    lastSequence = frame.Sequence;
                    if (detectStamina(frame, options) && ++hits >= DetectionHitThreshold)
                        return frame;
                }
            }

            if (shutdown.Token.WaitHandle.WaitOne(timing.ScanInterval))
                shutdown.Token.ThrowIfCancellationRequested();
        }

        return null;
    }

    private bool RefillStamina(CapturedFrame frame, bool safeMode)
    {
        if (!input.PressStamina(frame, safeMode))
            return false;

        try
        {
            return !shutdown.Token.WaitHandle.WaitOne(timing.RefillKeyDuration);
        }
        finally
        {
            input.ReleaseStamina();
        }
    }

    private void ReportError(Exception error)
    {
        try { onError?.Invoke(error); }
        catch { }
    }
}
