using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Services.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowService
{
    public Task<CrewTaskResponse> ExecuteCrewTaskAsync(CrewTaskCommand command, CancellationToken cancellationToken)
    {
        var action = command.Action;
        bool allowed = action switch
        {
            CrewTaskAction.Inbox or CrewTaskAction.Accept or CrewTaskAction.Decline or CrewTaskAction.Bundle or
                CrewTaskAction.CaptureAdmission or CrewTaskAction.ResultBatch or CrewTaskAction.ReportIncident or
                CrewTaskAction.SubmitIncidentVerification or
                CrewTaskAction.Progress or CrewTaskAction.Complete or CrewTaskAction.SubmitNormal => command.Role == UserRoleCode.RepairCrew,
            CrewTaskAction.Get or CrewTaskAction.Evidence => command.Role is UserRoleCode.ProjectManager or UserRoleCode.Supervisor or UserRoleCode.RepairCrew,
            CrewTaskAction.List or CrewTaskAction.Results or CrewTaskAction.ListNormalPackages or
                CrewTaskAction.GetNormalPackage or CrewTaskAction.GetNormalExecution =>
                command.Role is UserRoleCode.ProjectManager or UserRoleCode.Supervisor,
            CrewTaskAction.DecideNormalPackage or CrewTaskAction.ConfirmNormalPackage => command.Role == UserRoleCode.Supervisor,
            _ => command.Role == UserRoleCode.ProjectManager
        };
        if (!allowed) return Reject(403, "access_forbidden");

        var read = action is CrewTaskAction.List or CrewTaskAction.Inbox or CrewTaskAction.Get or CrewTaskAction.Bundle or
            CrewTaskAction.Evidence or CrewTaskAction.Progress or CrewTaskAction.Results or CrewTaskAction.ListNormalPackages or
            CrewTaskAction.GetNormalPackage or CrewTaskAction.GetNormalExecution;
        if (action != CrewTaskAction.Inbox && command.ProjectId is null)
            return Reject(400, "validation_error");
        if (command.ActorId == Guid.Empty || command.ProjectId == Guid.Empty || command.TaskId == Guid.Empty)
            return Reject(400, "validation_error");

        if (!read)
        {
            var versionRequired = action is not (CrewTaskAction.Create or CrewTaskAction.ResultBatch or
                CrewTaskAction.CaptureAdmission or CrewTaskAction.SubmitNormalPackage);
            if (string.IsNullOrWhiteSpace(command.Key) || versionRequired && string.IsNullOrWhiteSpace(command.ExpectedVersion))
                return Reject(428, "precondition_required");
            if (!Guid.TryParseExact(command.Key, "D", out var key) || key == Guid.Empty ||
                versionRequired && !(command.ExpectedVersion is { Length: > 2 } tag && tag[0] == '"' && tag[^1] == '"' &&
                    !tag.AsSpan(1, tag.Length - 2).Contains('"')))
                return Reject(400, "validation_error");
            command = command with { Key = key.ToString("D"), ExpectedVersion = versionRequired ? command.ExpectedVersion![1..^1] : null };
        }

        return repository.ExecuteCrewTaskAsync(command, cancellationToken);

        static Task<CrewTaskResponse> Reject(int status, string code) => Task.FromResult(new CrewTaskResponse(status, code));
    }
}
