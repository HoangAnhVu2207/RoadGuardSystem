using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
namespace RoadGuardSystem.Repositories.Inspections;

public sealed record DefectGroupCommand(Guid ActorId, UserRoleCode Role, Guid ProjectId, Guid? GroupId,
    Guid? ResourceId, string Action, object? Input, string? Key, string? ExpectedVersion);

public interface IDefectGroupRepository
{
    Task<DefectGroupResultFact> ExecuteAsync(DefectGroupCommand command,
        Func<CancellationToken, Task<bool>> projectGuard, CancellationToken cancellationToken);
}
