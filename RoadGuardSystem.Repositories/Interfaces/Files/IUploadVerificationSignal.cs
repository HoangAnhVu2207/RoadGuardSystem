namespace RoadGuardSystem.Repositories.Files;

/// <summary>An optional process-local hint; the database remains the durable queue.</summary>
public interface IUploadVerificationSignal
{
    // Nonblocking and nonthrowing, including when a hint is already pending.
    void Notify();
    Task WaitAsync(TimeSpan fallback, CancellationToken cancellationToken);
}
