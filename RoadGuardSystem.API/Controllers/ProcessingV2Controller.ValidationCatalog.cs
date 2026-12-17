using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.API.Constants;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class ProcessingV2Controller
{
    public sealed record ValidationCatalogRun(Guid RunId, Guid ModelVersionId, string DatasetSplitId,
        string MeasurementType, string Unit, string Status);
    public sealed record ValidationCatalogPair(Guid GroundTruthId, Guid DerivedMeasurementId, string SampleId,
        Guid RoadSectionVersionId, string MeasurementType, string Unit, string DerivedUnit);
    public sealed record ValidationCatalog(ValidationCatalogRun[] Runs, ValidationCatalogPair[] Pairs,
        int? NextRunOffset, int? NextPairOffset);

    [Authorize, Authentication.WebCookieEligible]
    [HttpGet("projects/{projectId:guid}/validation-runs", Name = "listProjectValidationRuns")]
    [ProducesResponseType<ValidationCatalog>(200)]
    public async Task<IActionResult> ListValidationRuns(Guid projectId, [FromServices] RoadGuardDbContext db,
        [FromServices] IProjectScopeGuard guard, CancellationToken ct,
        [FromQuery] int limit = 25, [FromQuery] int runOffset = 0, [FromQuery] int pairOffset = 0,
        [FromQuery] string? runSort = null, [FromQuery] string? pairSort = null)
    {
        if (!TryActor(out var actor, out var role)) return Problem(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) ||
            await guard.AuthorizeAsync(actor, role, projectId, ct) is null)
            return Problem(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        if (runSort is not (null or "datasetAsc" or "datasetDesc") || pairSort is not (null or "sampleAsc" or "sampleDesc") ||
            limit is < 1 or > 100 || runOffset < 0 || pairOffset < 0 ||
            runOffset > int.MaxValue - limit || pairOffset > int.MaxValue - limit)
            return Problem(400, ApiErrorCodes.ValidationError, "Invalid page");
        var query = db.ValidationRuns.AsNoTracking().Where(r => r.ProjectId == projectId);
        var ordered = runSort switch
        {
            "datasetAsc" => query.OrderBy(r => r.DatasetSplitId).ThenBy(r => r.Id),
            "datasetDesc" => query.OrderByDescending(r => r.DatasetSplitId).ThenBy(r => r.Id),
            _ => query.OrderBy(r => r.Id)
        };
        var runs = await ordered.Skip(runOffset).Take(limit + 1)
            .Select(r => new { r.Id, r.ModelVersionId, r.DatasetSplitId, r.MeasurementType, r.Unit, r.Status })
            .ToArrayAsync(ct);
        string[] units = ["mm", "cm", "m"];
        var candidates = (from g in db.GroundTruthMeasurements.AsNoTracking()
                          join session in db.FieldInspectionSessions on g.FieldInspectionSessionId equals session.Id
                          join d in db.DerivedMeasurements on g.SampleId equals d.SampleId
                          join data in db.SurveyDataVersions on d.SurveyDataVersionId equals data.Id
                          join survey in db.Surveys on data.SurveyId equals survey.Id
                          where session.ProjectId == projectId && survey.ProjectId == projectId &&
                              g.Value.HasValue && g.ValueState == "KNOWN" && d.Status == DerivedMeasurementStatus.Published &&
                              g.MeasurementType == d.MeasurementType && g.RoadSectionVersionId == d.RoadSectionVersionId &&
                              (g.MeasurementType == MeasurementType.DepressionDepth || g.MeasurementType == MeasurementType.SlabFaultingHeight ||
                               g.MeasurementType == MeasurementType.ShoulderErosionExtent) &&
                              units.Contains(EF.Functions.Collate(g.Unit.Trim(), "Latin1_General_100_CI_AS")) && units.Contains(EF.Functions.Collate(d.Unit.Trim(), "Latin1_General_100_CI_AS"))
                          select new { g, d });
        var pairs = await (pairSort == "sampleDesc" ? candidates.OrderByDescending(x => x.g.SampleId) : candidates.OrderBy(x => x.g.SampleId))
            .ThenBy(x => x.g.Id).ThenBy(x => x.d.Id).Skip(pairOffset).Take(limit + 1)
            .Select(x => new ValidationCatalogPair(x.g.Id, x.d.Id, x.g.SampleId, x.g.RoadSectionVersionId,
                               x.g.MeasurementType == MeasurementType.DepressionDepth ? "DEPRESSION_DEPTH" :
                               x.g.MeasurementType == MeasurementType.SlabFaultingHeight ? "SLAB_FAULTING_HEIGHT" : "SHOULDER_EROSION_EXTENT",
                               x.g.Unit, x.d.Unit)).ToArrayAsync(ct);
        return Ok(new ValidationCatalog(runs.Take(limit).Select(r => new ValidationCatalogRun(r.Id, r.ModelVersionId,
            r.DatasetSplitId, r.MeasurementType, r.Unit, r.Status.ToString().ToUpperInvariant())).ToArray(),
            pairs.Take(limit).ToArray(), runs.Length > limit ? runOffset + limit : null,
            pairs.Length > limit ? pairOffset + limit : null));
    }
}
