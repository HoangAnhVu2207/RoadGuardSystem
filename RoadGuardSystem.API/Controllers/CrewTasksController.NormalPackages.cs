using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class CrewTasksController
{
    private const string NormalPackagesRoute = "~/api/v{version:apiVersion}/projects/{projectId:guid}/repair-packages";

    [HttpGet(NormalPackagesRoute + "/submissions")]
    public Task<IActionResult> NormalPackages(Guid projectId, CancellationToken token,
        [FromQuery] string? cursor = null, [FromQuery] int limit = 50) =>
        Run(CrewTaskAction.ListNormalPackages, projectId, null, new NormalPlanListQuery(limit, cursor), token);

    [HttpPost(NormalPackagesRoute + "/submissions")]
    public Task<IActionResult> SubmitNormalPlan(Guid projectId, NormalPlanSubmitInput input, CancellationToken token) =>
        Run(CrewTaskAction.SubmitNormalPackage, projectId, null, input, token);

    [HttpGet(NormalPackagesRoute + "/{packageId:guid}")]
    public Task<IActionResult> NormalPackage(Guid projectId, Guid packageId, CancellationToken token) =>
        Run(CrewTaskAction.GetNormalPackage, projectId, packageId, null, token);

    [HttpPost(NormalPackagesRoute + "/{packageId:guid}/decision")]
    public Task<IActionResult> DecideNormalPlan(Guid projectId, Guid packageId, NormalPlanDecisionInput input, CancellationToken token) =>
        Run(CrewTaskAction.DecideNormalPackage, projectId, packageId, input, token);

    [HttpPost(NormalPackagesRoute + "/{packageId:guid}/withdraw")]
    public Task<IActionResult> WithdrawNormalPlan(Guid projectId, Guid packageId, NormalWithdrawalInput input, CancellationToken token) =>
        Run(CrewTaskAction.WithdrawNormalPackage, projectId, packageId, input, token);

    [HttpPost(NormalPackagesRoute + "/{packageId:guid}/recurrences")]
    public Task<IActionResult> LinkNormalRecurrence(Guid projectId, Guid packageId, NormalRecurrenceInput input, CancellationToken token) =>
        Run(CrewTaskAction.LinkNormalRecurrence, projectId, packageId, input, token);

    [HttpPost(NormalPackagesRoute + "/{packageId:guid}/dispatch")]
    public Task<IActionResult> DispatchNormalPlan(Guid projectId, Guid packageId, NormalPlanDispatchInput input, CancellationToken token) =>
        Run(CrewTaskAction.DispatchNormalPackage, projectId, packageId, input, token);

    [HttpGet(NormalPackagesRoute + "/{packageId:guid}/execution")]
    public Task<IActionResult> NormalExecution(Guid projectId, Guid packageId, CancellationToken token) =>
        Run(CrewTaskAction.GetNormalExecution, projectId, packageId, null, token);

    [HttpPost(NormalPackagesRoute + "/{packageId:guid}/attempts/{attemptId:guid}/review")]
    public Task<IActionResult> ReviewNormalAttempt(Guid projectId, Guid packageId, Guid attemptId, NormalAttemptReviewBody input,
        CancellationToken token) =>
        Run(CrewTaskAction.ReviewNormalAttempt, projectId, packageId,
            new NormalAttemptReviewInput(attemptId, input.Decision, input.Reason, input.NextEndsAt), token);

    [HttpPost(NormalPackagesRoute + "/{packageId:guid}/final-confirmation")]
    public Task<IActionResult> ConfirmNormalPackage(Guid projectId, Guid packageId, NormalPackageConfirmInput input,
        CancellationToken token) =>
        Run(CrewTaskAction.ConfirmNormalPackage, projectId, packageId, input, token);
}
