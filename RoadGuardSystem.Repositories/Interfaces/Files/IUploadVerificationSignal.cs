namespace RoadGuardSystem.Repositories.Files;

/// <summary>Process-local hints for uploads that have already entered the durable SQL queue.</summary>
public interface IUploadVerificationSignal
{
    void Notify(Guid uploadId);
    Task<Guid?> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken);
}
