using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Inspections;
namespace RoadGuardSystem.Services.Inspections;

public interface IDefectGroupService
{
    Task<DefectGroupResult> ExecuteAsync(DefectGroupCommand command, CancellationToken cancellationToken);
}
