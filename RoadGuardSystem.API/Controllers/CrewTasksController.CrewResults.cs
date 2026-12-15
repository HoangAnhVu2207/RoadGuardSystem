using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class CrewTasksController
{
    [HttpPost("{taskId:guid}/result-batches")]
    public Task<IActionResult> Batch(Guid projectId, Guid taskId, CrewResultBatchInput input, CancellationToken token) =>
        Run(CrewTaskAction.ResultBatch, projectId, taskId, input, token);

    [HttpGet("{taskId:guid}/progress")]
    public Task<IActionResult> Progress(Guid projectId, Guid taskId, CancellationToken token,
        [FromQuery] Guid? assignmentId = null, [FromQuery] int? round = null, [FromQuery] Guid? batchId = null) =>
        Run(CrewTaskAction.Progress, projectId, taskId, new CrewTaskProgressQuery(assignmentId, round, batchId), token);

    [HttpPost("{taskId:guid}/complete")]
    public Task<IActionResult> Complete(Guid projectId, Guid taskId, CrewTaskCompleteInput input, CancellationToken token) =>
        Run(CrewTaskAction.Complete, projectId, taskId, input, token);

    [HttpPost("{taskId:guid}/submit-normal")]
    public Task<IActionResult> SubmitNormal(Guid projectId, Guid taskId, CrewTaskSubmitNormalInput input, CancellationToken token) =>
        Run(CrewTaskAction.SubmitNormal, projectId, taskId, input, token);
}
