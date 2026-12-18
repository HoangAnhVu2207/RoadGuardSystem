using System.Text.Json.Serialization;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Cases;

namespace RoadGuardSystem.Repositories.Surveys;

public sealed class DroneMissionException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public sealed record DroneMissionActor(Guid Id, UserRoleCode Role);
public sealed record DroneMissionCommand(Guid Key, string? Version);
public sealed record DroneMissionResult(int Status, object Payload, string? Version = null);
public sealed record DroneRouteStrip(Guid SectionId, string StripId, decimal FromM, decimal ToM, bool ReverseSection);

// These records form the input to the persisted receipt hash. Preserve member names and order.
public sealed record OfferDroneMission(Guid RouteId, Guid OperatorId, string GeometryVersion,
    MissionLeg[] Legs, MissionVerificationTarget[] VerificationTargets,
    DateTimeOffset DueAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PlanMode = null);
public sealed record MissionLeg(Guid LegId, decimal FromM, decimal ToM, string StripId);
public sealed record MissionVerificationTarget(Guid CaseId, Guid ReportId, Guid PointId);
public sealed record RespondToDroneMission(string Decision, Guid? DroneId, string? Reason);
public sealed record AttachDroneClip(Guid VideoFileId, string GeometryVersion, Guid? TelemetryFileId, Guid? ReplacesClipId);
public sealed record RequestDroneSupplement(Guid[] LegIds, string Reason);
public sealed record ConfirmDroneStrips(Guid[] ReviewIds);

public sealed record DroneMissionOperationsQuery(string? Search, Guid? RouteId, Guid? OperatorId, string? State,
    int Limit, string? Cursor, string? Sort = null, bool? NeedsSupplement = null, string? AiState = null);
public sealed record DroneSupplementLeg(Guid LegId, string State);
public sealed record DroneMissionOperationsItem(Guid MissionId, Guid ProjectId, Guid RouteId, Guid OperatorId,
    string? OperatorName, string State, bool NeedsSupplement, string Version, Guid? DroneId, string? DroneName,
        DateTimeOffset? AssignedAt, DateTimeOffset? DueAt, DateTimeOffset? AcceptedAt, DateTimeOffset? FirstSubmittedAt, bool? IsLate, string? MissionCode, string AiState, DroneSupplementLeg[] SupplementLegs,
        string? RouteCode = null);
public sealed record DroneMissionOperationsPage(DroneMissionOperationsItem[] Items, string? NextCursor);

public interface IDroneMissionRepository
{
    Task<DroneMissionResult> OfferAsync(DroneMissionActor actor, Guid project, OfferDroneMission input, DroneMissionCommand command, CancellationToken ct);
    Task<DroneMissionResult> RespondAsync(DroneMissionActor actor, Guid project, Guid mission, RespondToDroneMission input, DroneMissionCommand command, CancellationToken ct);
    Task<DroneMissionResult> ReadAsync(DroneMissionActor actor, Guid project, Guid mission, CancellationToken ct);
    Task<DroneMissionResult> ListAsync(DroneMissionActor actor, Guid? project, Guid? after, int limit, CancellationToken ct, string? search = null);
    Task<DroneMissionResult> SearchAsync(DroneMissionActor actor, Guid project, DroneMissionOperationsQuery input,
        IRoutingCursorCodec codec, CancellationToken ct);
    Task<DroneMissionResult> DronesAsync(DroneMissionActor actor, Guid project, Guid mission, Guid? after, int limit, CancellationToken ct);
    Task<DroneMissionResult> CoverageAsync(DroneMissionActor actor, Guid project, Guid mission, CancellationToken ct);
    Task<DroneMissionResult> AttachClipAsync(DroneMissionActor actor, Guid project, Guid mission, Guid leg, AttachDroneClip input, DroneMissionCommand command, CancellationToken ct);
    Task<DroneMissionResult> SupplementAsync(DroneMissionActor actor, Guid project, Guid mission, RequestDroneSupplement input, DroneMissionCommand command, CancellationToken ct);
    Task<DroneMissionResult> ConfirmStripsAsync(DroneMissionActor actor, Guid project, Guid mission, ConfirmDroneStrips input, DroneMissionCommand command, CancellationToken ct);
}
