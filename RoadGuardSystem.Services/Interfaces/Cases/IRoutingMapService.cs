using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Routing;

namespace RoadGuardSystem.Services.Cases;

public sealed record RoutingResult(int Status, string? Code = null, object? Value = null);

public interface IRoutingMapService
{
    Task<RoutingResult> MapAsync(Guid actor, UserRoleCode role, string? bbox, int limit, string? cursor,
        bool history, CancellationToken token);
    Task<RoutingResult> CandidatesAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId, Guid? evidenceId,
        int limit, string? cursor, CancellationToken token);
    Task<RoutingResult> AssessReporterAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId, CancellationToken token);
    Task<RoutingResult> VerificationInboxAsync(Guid actor, UserRoleCode role, Guid projectId, int limit, string? cursor, CancellationToken token);
    Task<RoutingResult> SearchVerificationAsync(Guid actor, UserRoleCode role, Guid projectId,
        VerificationOperationsQuery input, CancellationToken ct);
    Task<RoutingResult> SearchReporterAsync(Guid actor, UserRoleCode role, string? search, int limit,
        string? cursor, CancellationToken ct, string? sort = null);
    Task<RoutingResult> VerificationAsync(Guid actor, UserRoleCode role, Guid caseId, CancellationToken token);
    Task<RoutingResult> ReporterInboxAsync(Guid actor, UserRoleCode role, int limit, string? cursor, CancellationToken token);
    Task<RoutingResult> AssignReporterAsync(Guid actor, UserRoleCode role, Guid caseId, string expectedVersion,
        ReporterRoutingAssignment input, string key, Guid? correlation, CancellationToken token);
    Task<RoutingResult> HistoryAsync(Guid actor, UserRoleCode role, Guid caseId, int limit, string? cursor,
        CancellationToken token);
    Task<RoutingResult> DecideAsync(Guid actor, UserRoleCode role, Guid caseId, string expectedVersion, string key,
        CaseRoutingDecisionInput input, Guid? correlation, CancellationToken token);
}
