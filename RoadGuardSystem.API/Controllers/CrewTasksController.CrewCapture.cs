using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class CrewTasksController
{
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpPost("{taskId:guid}/capture-admissions")]
    public Task<IActionResult> CaptureAdmission(Guid projectId, Guid taskId, CrewTaskCaptureAdmissionInput input,
        CancellationToken token) => Run(CrewTaskAction.CaptureAdmission, projectId, taskId, input, token);
}
