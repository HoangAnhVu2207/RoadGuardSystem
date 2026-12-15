using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Surveys;

namespace RoadGuardSystem.Services.Surveys;

public sealed class DroneMissionService(IDroneMissionRepository missions)
{
    public Task<DroneMissionResult> ForAsync(DroneMissionActor actor, UserRoleCode? required,
        Func<IDroneMissionRepository, Task<DroneMissionResult>> action)
    {
        if (actor.Role is not (UserRoleCode.ProjectManager or UserRoleCode.DroneOperator) ||
            (required.HasValue && actor.Role != required.Value))
            throw new DroneMissionException(403, "access_forbidden");
        return action(missions);
    }
}
