using Microsoft.Extensions.Configuration;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Inspections;
namespace RoadGuardSystem.Services.Implementations.Inspections;

public sealed class DefectGroupService(IDefectGroupRepository repository, IProjectScopeGuard guard, IConfiguration configuration) : IDefectGroupService
{
    public Task<DefectGroupResult> ExecuteAsync(DefectGroupCommand command, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("Features:DefectGroupsEnabled")) return Task.FromResult(new DefectGroupResult(404, "feature_disabled"));
        var read = command.Action is "list" or "get" or "history" or "batches" or "batch" or "batch-history";
        var crewRead = command.Action is "batches" or "batch";
        if (command.ActorId == Guid.Empty || command.ProjectId == Guid.Empty || command.GroupId == Guid.Empty || command.ResourceId == Guid.Empty)
            return Task.FromResult(new DefectGroupResult(400, "validation_error"));
        if (read ? command.Role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) &&
            !(crewRead && command.Role == UserRoleCode.RepairCrew) : command.Role != UserRoleCode.ProjectManager)
            return Task.FromResult(new DefectGroupResult(403, "access_forbidden"));
        if (!read)
        {
            if (command.Action != "preview" && string.IsNullOrWhiteSpace(command.Key) ||
                command.Action != "create" && string.IsNullOrWhiteSpace(command.ExpectedVersion))
                return Task.FromResult(new DefectGroupResult(428, "precondition_required"));
            if (command.Key is not null && (command.Key.Length > 150 || command.Key.Any(x => x is < '!' or > '~')) || command.Input is null)
                return Task.FromResult(new DefectGroupResult(400, "validation_error"));
        }
        return repository.ExecuteAsync(command, async token =>
            await guard.AuthorizeAsync(command.ActorId, command.Role, command.ProjectId, token) is not null, cancellationToken);
    }
}
