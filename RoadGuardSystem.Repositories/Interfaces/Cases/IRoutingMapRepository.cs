using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Routing;

namespace RoadGuardSystem.Repositories.Cases;

public interface IRoutingCursorCodec
{
    string Protect(string value);
    string Unprotect(string value);
}

public interface IRoutingMapRepository
{
    Task GuardAsync(Guid actor, UserRoleCode role, Guid? caseId, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task<RoutingMapView> MapAsync(Guid actor, UserRoleCode role, string? bbox, int limit, string? cursor, bool includeHistorical, CancellationToken token);
    Task<RoutingCandidatesView> CandidatesAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId, Guid? evidenceId,
        int limit, string? cursor, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task<ReporterRoutingAssessment> AssessReporterAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task<ReporterVerificationInboxPage> VerificationInboxAsync(Guid actor, UserRoleCode role, Guid projectId,
        int limit, string? cursor, Func<Guid, CancellationToken, Task<bool>> access, CancellationToken token);
    Task<VerificationOperationsPage> SearchVerificationAsync(Guid actor, UserRoleCode role, Guid projectId,
        VerificationOperationsQuery input, Func<Guid, CancellationToken, Task<bool>> access, CancellationToken ct);
    Task<RoutingOperationsPage> SearchReporterAsync(Guid actor, UserRoleCode role, string? input,
        int limit, string? cursor, CancellationToken ct, string? sort = null);
    Task<ReporterVerificationView> VerificationAsync(Guid actor, UserRoleCode role, Guid caseId,
        Func<Guid, CancellationToken, Task<bool>> access, CancellationToken token);
    Task<ReporterRoutingInboxPage> ReporterInboxAsync(Guid actor, UserRoleCode role, int limit, string? cursor, CancellationToken token);
    Task<ReporterRoutingAssigned> AssignReporterAsync(Guid actor, UserRoleCode role, Guid caseId, string expectedVersion,
        ReporterRoutingAssignment input, Guid? correlation, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task GuardReporterAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId, Guid? requestedProject,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task<RoutingDecisionPage> HistoryAsync(Guid actor, UserRoleCode role, Guid caseId, int limit, string? cursor,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task<RoutingWriteView> DecideAsync(Guid actor, UserRoleCode role, Guid caseId, string expectedVersion,
        CaseRoutingDecisionInput input, Guid? correlation, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task GuardDecisionAsync(Guid actor, UserRoleCode role, Guid caseId, CaseRoutingDecisionInput input,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task ValidateTriageAsync(Guid actor, UserRoleCode role, CaseCommand command, CancellationToken token);
    Task RecordTriageAsync(Guid actor, CaseCommand command, CancellationToken token);
}
