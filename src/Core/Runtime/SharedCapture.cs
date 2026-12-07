using System.Diagnostics;
using XXB.Core.Abstractions;

namespace XXB.Core.Runtime;

public sealed class SharedCapture : IDisposable, IAsyncDisposable
{
    private static readonly CaptureResult Empty = new(null, null);
    private static readonly CaptureResult Stale = new(null, "截图没有更新");
    private readonly IWindowCapture capture;
    private readonly TimeSpan frameAge;
    private readonly object gate = new();
    private readonly TaskCompletionSource workerStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TimeSpan frameDelay = TimeSpan.FromMilliseconds(33);
    private Snapshot latest = new(Empty, 0);
    private WindowIdentity? target;
    private long generation;
    private long retryAt;
    private bool disposed;

    public SharedCapture(IWindowCapture capture, TimeSpan? maximumFrameAge = null)
    {
        this.capture = capture;
        frameAge = maximumFrameAge ?? TimeSpan.FromSeconds(1);
        var worker = new Thread(CaptureLoop) { IsBackground = true, Name = "XXB screenshot capture" };
        worker.Start();
    }

    public CaptureResult Latest
    {
        get
        {
            var snapshot = Volatile.Read(ref latest);
            return snapshot.Result.Frame is not null && Stopwatch.GetElapsedTime(snapshot.Timestamp) >= frameAge
                ? Stale : snapshot.Result;
        }
    }

    public void SetFrameDelay(TimeSpan delay)
    {
        if (delay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delay));

        lock (gate)
        {
            if (disposed || frameDelay == delay)
                return;

            frameDelay = delay;
            Monitor.PulseAll(gate);
        }
    }

    public void Start(WindowIdentity identity)
    {
        lock (gate)
        {
            if (disposed || target == identity)
                return;

            generation++;
            target = identity;
            retryAt = 0;
            Volatile.Write(ref latest, new Snapshot(Empty, 0));
            Monitor.PulseAll(gate);
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            generation++;
            target = null;
            retryAt = 0;
            Volatile.Write(ref latest, new Snapshot(Empty, 0));
            Monitor.PulseAll(gate);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;

            disposed = true;
            generation++;
            target = null;
            retryAt = 0;
            Volatile.Write(ref latest, new Snapshot(Empty, 0));
            Monitor.PulseAll(gate);
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return new ValueTask(workerStopped.Task);
    }

    private void CaptureLoop()
    {
        try
        {
            while (true)
            {
                WindowIdentity identity;
                long captureGeneration;
                lock (gate)
                {
                    while (!disposed && target is null)
                        Monitor.Wait(gate);
                    if (disposed)
                        return;

                    identity = target!;
                    captureGeneration = generation;
                    var remaining = retryAt - Stopwatch.GetTimestamp();
                    if (remaining > 0)
                    {
                        Monitor.Wait(gate, TimeSpan.FromSeconds(remaining / (double)Stopwatch.Frequency));
                        continue;
                    }
                }

                var captureStartedAt = Stopwatch.GetTimestamp();
                CaptureResult result;
                try
                {
                    // PrintWindow is synchronous; keep one capture in flight instead of abandoning blocked calls.
                    result = capture.Capture(identity);
                }
                catch (Exception error)
                {
                    result = new CaptureResult(null, error.Message);
                }

                lock (gate)
                {
                    if (disposed)
                        return;
                    if (captureGeneration != generation || target != identity)
                        continue;

                    var capturedAt = Stopwatch.GetTimestamp();
                    Volatile.Write(ref latest, new Snapshot(result, capturedAt));
                    retryAt = result.Frame is null ? capturedAt + Stopwatch.Frequency / 2 : 0;
                    var remainingDelay = frameDelay - Stopwatch.GetElapsedTime(captureStartedAt);
                    Monitor.Wait(gate, result.Frame is null
                        ? TimeSpan.FromMilliseconds(500)
                        : remainingDelay > TimeSpan.Zero ? remainingDelay : TimeSpan.Zero);
                }
            }
        }
        finally
        {
            workerStopped.TrySetResult();
        }
    }

    private sealed record Snapshot(CaptureResult Result, long Timestamp);
}
