namespace XXB.Core.Abstractions;

public sealed record WindowIdentity(string Title, string Process, string ClassName);
public sealed record CapturedFrame(long Sequence, int Width, int Height, ReadOnlyMemory<byte> Bgra,
    nint Window = 0, uint ProcessId = 0);
public sealed record CaptureResult(CapturedFrame? Frame, string? Reason);

public interface IWindowCapture
{
    IReadOnlyList<WindowIdentity> ListWindows();
    CaptureResult Capture(WindowIdentity target);
}
