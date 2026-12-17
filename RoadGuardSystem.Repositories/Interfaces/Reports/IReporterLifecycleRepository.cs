using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports;

namespace RoadGuardSystem.Repositories.Reports;

public interface IReporterLifecycleRepository
{
    Task<OwnReportProgressFact> ProgressAsync(Guid actorId, Guid reportId, CancellationToken ct);
    Task GuardRequestAsync(Guid actorId, Guid caseId, Guid reportId,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken ct);
    Task<ReporterSupplementRequestedFact> RequestAsync(Guid actorId, Guid caseId, Guid reportId, string expectedVersion,
        string reasonCode, string message, Guid? correlationId, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken ct);
    Task<OwnReportFact> ReadAsync(Guid actorId, Guid reportId, CancellationToken ct);
    Task<OwnReportPageFact> ListAsync(Guid actorId, int pageSize, string? cursor, CancellationToken ct, string? search = null);
    Task GuardAsync(Guid actorId, Guid reportId, IReadOnlyList<VerifiedEvidenceReference> evidence, CancellationToken ct);
    Task<OwnReportFact> SupplementAsync(Guid actorId, Guid reportId, string expectedVersion, string description,
        IReadOnlyList<VerifiedEvidenceReference> evidence, Guid? correlationId, CancellationToken ct);
    Task<(Guid FileId, Guid? PublicationId, string? FileVersion, bool IsRepairPhoto)> ResolveDownloadAsync(Guid actorId,
        Guid reportId, Guid evidenceId, CancellationToken ct);
}
