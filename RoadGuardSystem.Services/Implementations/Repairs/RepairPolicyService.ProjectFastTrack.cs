using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Services.Implementations.Repairs;

public sealed partial class RepairPolicyService
{
    public Task<ProjectFastTrackPolicyResult> ExecuteProjectPolicyAsync(
        ProjectFastTrackPolicyCommand command, CancellationToken cancellationToken)
    {
        var mayReadAsSupervisor = command.Action == ProjectFastTrackPolicyAction.ReadRevision;
        if (command.Role != UserRoleCode.ProjectManager &&
            !(mayReadAsSupervisor && command.Role == UserRoleCode.Supervisor))
            return Result(403, "access_forbidden");

        if (command.ActorId == Guid.Empty || command.ProjectId == Guid.Empty || command.ResourceId == Guid.Empty)
            return Result(400, "validation_error");

        if (command.Action is ProjectFastTrackPolicyAction.CreateDraft or ProjectFastTrackPolicyAction.Publish)
        {
            if (string.IsNullOrWhiteSpace(command.Key)) return Result(428, "precondition_required");
            if (!Guid.TryParseExact(command.Key, "D", out var key) || key == Guid.Empty)
                return Result(400, "validation_error");
            command = command with { Key = key.ToString("D") };
        }

        if (command.Action == ProjectFastTrackPolicyAction.Publish)
        {
            if (string.IsNullOrWhiteSpace(command.IfMatch)) return Result(428, "precondition_required");
            if (!System.Net.Http.Headers.EntityTagHeaderValue.TryParse(command.IfMatch, out var tag) ||
                tag.IsWeak || tag.Tag == "*")
                return Result(400, "validation_error");
            command = command with { IfMatch = tag.Tag[1..^1] };
        }

        return repository.ExecuteProjectPolicyAsync(command, cancellationToken);

        static Task<ProjectFastTrackPolicyResult> Result(int status, string code) =>
            Task.FromResult(new ProjectFastTrackPolicyResult(status, code));
    }
}

