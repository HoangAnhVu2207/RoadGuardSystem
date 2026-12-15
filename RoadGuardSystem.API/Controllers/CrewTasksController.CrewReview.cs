using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class CrewTasksController
{
    [HttpGet("~/api/v{version:apiVersion}/projects/{projectId:guid}/results")]
    public Task<IActionResult> Results(Guid projectId, [FromQuery] Guid taskId, CancellationToken token,
        [FromQuery] string? cursor = null, [FromQuery] int limit = 50) =>
        Run(CrewTaskAction.Results, projectId, taskId, new CrewTaskListQuery(null, cursor, limit), token);

    [HttpPost("~/api/v{version:apiVersion}/projects/{projectId:guid}/results/{resultId:guid}/review")]
    public Task<IActionResult> Review(Guid projectId, Guid resultId, CrewTaskResultReviewInput input, CancellationToken token) =>
        Run(CrewTaskAction.Review, projectId, resultId, input, token);
}
