using System.Threading.Channels;

namespace RoadGuardSystem.Repositories.Files;

// Best-effort wakeups only. A full channel or process restart is covered by the SQL scan.
public sealed class UploadVerificationSignal : IUploadVerificationSignal
{
    private readonly Channel<Guid> _ready = Channel.CreateBounded<Guid>(64);

    public void Notify(Guid uploadId) => _ready.Writer.TryWrite(uploadId);

    public async Task<Guid?> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (timeout <= TimeSpan.Zero) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try { return await _ready.Reader.ReadAsync(deadline.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
    }
}
