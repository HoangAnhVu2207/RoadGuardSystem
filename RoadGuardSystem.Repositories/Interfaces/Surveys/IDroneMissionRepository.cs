using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Surveys;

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

public interface IDroneMissionRepository
{
    Task<DroneMissionResult> OfferAsync(DroneMissionActor actor, Guid project, DroneMissionOffer input, DroneMissionCommand command, CancellationToken ct);
    Task<DroneMissionResult> RespondAsync(DroneMissionActor actor, Guid project, Guid mission, DroneMissionResponse input, DroneMissionCommand command, CancellationToken ct);
    Task<DroneMissionResult> ReadAsync(DroneMissionActor actor, Guid project, Guid mission, CancellationToken ct);
    Task<DroneMissionResult> ListAsync(DroneMissionActor actor, Guid? project, Guid? after, int limit, CancellationToken ct);
    Task<DroneMissionResult> DronesAsync(DroneMissionActor actor, Guid project, Guid mission, Guid? after, int limit, CancellationToken ct);
    Task<DroneMissionResult> CoverageAsync(DroneMissionActor actor, Guid project, Guid mission, CancellationToken ct);
    Task<DroneMissionResult> AttachClipAsync(DroneMissionActor actor, Guid project, Guid mission, Guid leg, DroneClipInput input, DroneMissionCommand command, CancellationToken ct);
    Task<DroneMissionResult> SupplementAsync(DroneMissionActor actor, Guid project, Guid mission, DroneSupplementInput input, DroneMissionCommand command, CancellationToken ct);
    Task<DroneMissionResult> ConfirmStripsAsync(DroneMissionActor actor, Guid project, Guid mission, DroneStripConfirmationInput input, DroneMissionCommand command, CancellationToken ct);
}
