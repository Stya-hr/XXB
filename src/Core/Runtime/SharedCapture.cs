using System.Diagnostics;
using XXB.Core.Abstractions;

namespace XXB.Core.Runtime;

public sealed class SharedCapture(IWindowCapture capture, TimeSpan? maximumFrameAge = null) : IDisposable
{
    private static readonly CaptureResult Empty = new(null, null);
    private static readonly CaptureResult Stale = new(null, "截图没有更新");
    private readonly TimeSpan frameAge = maximumFrameAge ?? TimeSpan.FromSeconds(1);
    private Snapshot latest = new(Empty, 0);
    private WindowIdentity? target;
    private long retryAt;

    public CaptureResult Latest
    {
        get
        {
            var snapshot = Volatile.Read(ref latest);
            return snapshot.Result.Frame is not null && Stopwatch.GetElapsedTime(snapshot.Timestamp) >= frameAge
                ? Stale : snapshot.Result;
        }
    }

    public void Start(WindowIdentity identity)
    {
        if (Volatile.Read(ref target) is not null)
            return;

        Volatile.Write(ref latest, new Snapshot(Empty, 0));
        Volatile.Write(ref retryAt, 0);
        Volatile.Write(ref target, identity);
    }

    public bool CaptureNext()
    {
        var identity = Volatile.Read(ref target);
        if (identity is null)
            return false;

        var now = Stopwatch.GetTimestamp();
        if (now < Volatile.Read(ref retryAt))
            return false;

        CaptureResult result;
        try
        {
            result = capture.Capture(identity);
        }
        catch (Exception error)
        {
            result = new CaptureResult(null, error.Message);
        }

        var capturedAt = Stopwatch.GetTimestamp();
        Volatile.Write(ref latest, new Snapshot(result, capturedAt));
        Volatile.Write(ref retryAt, result.Frame is null ? capturedAt + Stopwatch.Frequency / 2 : 0);
        return true;
    }

    public void Stop()
    {
        Volatile.Write(ref target, null);
        Volatile.Write(ref retryAt, 0);
        Volatile.Write(ref latest, new Snapshot(Empty, 0));
    }

    public void Dispose() => Stop();

    private sealed record Snapshot(CaptureResult Result, long Timestamp);
}
