using System.Threading.Channels;
using RoadGuardSystem.Repositories.Files;

namespace RoadGuardSystem.Services.Files;

public sealed class UploadVerificationSignal : IUploadVerificationSignal
{
    private readonly Channel<byte> _pending = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
        AllowSynchronousContinuations = false
    });

    public void Notify() => _pending.Writer.TryWrite(0);

    public async Task WaitAsync(TimeSpan fallback, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(fallback);
        try { await _pending.Reader.ReadAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        // The timed-out read is cancelled and awaited: no abandoned reader can eat a later hint.
    }
}
