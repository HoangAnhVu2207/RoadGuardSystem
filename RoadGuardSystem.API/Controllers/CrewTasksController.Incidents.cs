using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class CrewTasksController
{
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpPost("{taskId:guid}/incidents")]
    public Task<IActionResult> ReportIncident(Guid projectId, Guid taskId, CrewIncidentReportInput input, CancellationToken token) =>
        Run(CrewTaskAction.ReportIncident, projectId, taskId, input, token);

    [HttpPost("{taskId:guid}/incidents/{incidentId:guid}/request-verification")]
    public Task<IActionResult> RequestIncidentVerification(Guid projectId, Guid taskId, Guid incidentId,
        CrewIncidentVerificationRequest input, CancellationToken token) =>
        Run(CrewTaskAction.RequestIncidentVerification, projectId, taskId, new CrewIncidentAction(incidentId, input), token);

    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpPost("{taskId:guid}/incidents/{incidentId:guid}/submit-verification")]
    public Task<IActionResult> SubmitIncidentVerification(Guid projectId, Guid taskId, Guid incidentId,
        CrewIncidentVerificationSubmission input, CancellationToken token) =>
        Run(CrewTaskAction.SubmitIncidentVerification, projectId, taskId, new CrewIncidentAction(incidentId, input), token);

    [HttpPost("{taskId:guid}/incidents/{incidentId:guid}/conclude")]
    public Task<IActionResult> ConcludeIncident(Guid projectId, Guid taskId, Guid incidentId,
        CrewIncidentConclusion input, CancellationToken token) =>
        Run(CrewTaskAction.ConcludeIncident, projectId, taskId, new CrewIncidentAction(incidentId, input), token);
}
