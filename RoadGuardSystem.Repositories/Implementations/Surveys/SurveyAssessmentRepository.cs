using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Processing;
using RoadGuardSystem.Repositories.Surveys;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed class SurveyAssessmentRepository(RoadGuardDbContext context, IdempotencyOperationService idempotency) : ISurveyAssessmentRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    internal static IOrderedQueryable<DatasetAssessment> LatestFirst(IQueryable<DatasetAssessment> assessments) =>
        assessments.OrderByDescending(x => x.ReviewedAt).ThenByDescending(x => x.Id);

    public async Task<AssessmentRecord?> ReadAsync(Guid dataset, Guid? assessment, CancellationToken token)
    {
        var query = context.Set<DatasetAssessment>().AsNoTracking().Where(x => x.DatasetId == dataset && (!assessment.HasValue || x.Id == assessment));
        var row = await LatestFirst(query).FirstOrDefaultAsync(token);
        if (row is null) return null;
        var items = await context.Set<DatasetAssessmentItem>().AsNoTracking().Where(x => x.AssessmentId == row.Id).OrderBy(x => x.Id).ToListAsync(token);
        return new(row.Id, dataset, row.MethodVersion, row.ReviewedBy, row.ReviewedAt, items.Select(ToItem).ToArray(), Convert.ToBase64String(row.RowVersion));
    }

    public async Task<AssessmentOutcome> CreateAsync(Guid actor, Guid project, Guid dataset, string version, IReadOnlyList<AssessmentItem> items,
        string key, string fingerprint, Guid? correlation, CancellationToken token)
    {
        try
        {
            var outcome = await idempotency.ExecuteAsync(actor, project, "DatasetAssessmentCreated", key, fingerprint, async ct =>
            {
                var source = await context.SurveyDataVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == dataset, ct);
                if (source is null) throw new AssessmentReject("not_found");
                if (!TryVersion(version, out var expectedVersion) || !source.RowVersion.SequenceEqual(expectedVersion)) throw new AssessmentReject("concurrency_conflict");
                var scopes = JsonSerializer.Deserialize<AssessmentScope[]>(source.ScopeManifest ?? "[]", JsonOptions) ?? [];
                var files = JsonSerializer.Deserialize<SourceFile[]>(source.SourceManifest, JsonOptions) ?? [];
                var verified = await context.UploadSessions.AsNoTracking().Where(x => files.Select(f => f.FileId).Contains(x.FileId) && x.Status == UploadSessionStatus.Verified).Select(x => x.FileId).ToListAsync(ct);
                foreach (var item in items)
                {
                    if (!scopes.Any(s => s.RouteVersionId == item.RouteVersionId && s.SegmentSetId == item.SegmentSetId && s.TargetBand == item.TargetBand && s.SegmentIds.Contains(item.SegmentId)) ||
                        item.Evidence.Any(e => !verified.Contains(e.FileId))) throw new AssessmentReject("assessment_validation_failed");
                }
                if (items.Any(item => item.PositionStatus == "PASS" && item.QualityStatus == "PASS" && item.CoverageStatus == "PASS") &&
                    (await SurveyVideoGpsChecks.ReadReviewAsync(context, source.Id, source.SourceManifest, ct)).BlockCode is { } gpsBlock)
                    throw new AssessmentReject(gpsBlock);
                var assessment = DatasetAssessment.Create(Guid.NewGuid(), dataset, actor, DateTimeOffset.UtcNow);
                context.Set<DatasetAssessment>().Add(assessment);
                context.Set<DatasetAssessmentItem>().AddRange(items.Select(i => DatasetAssessmentItem.Create(assessment.Id, i.RouteVersionId,
                    i.SegmentSetId, i.SegmentId, i.TargetBand, i.PositionStatus, i.QualityStatus, i.CoverageStatus, i.Reason.Trim(), JsonSerializer.Serialize(i.Evidence))));
                Audit(actor, assessment.Id, "dataset_assessment_created", correlation);
                var surveyTask = await (from survey in context.Surveys
                                        join task in context.SurveyRequests on survey.SurveyRequestId equals (Guid?)task.Id
                                        where survey.Id == source.SurveyId && survey.ProjectId == project && task.ProjectId == project
                                        select task).SingleOrDefaultAsync(ct);
                if (surveyTask is not null && surveyTask.ScopeFormatVersion == "BAND_V1")
                {
                    var assignment = await context.SurveyAssignments.SingleOrDefaultAsync(x => x.SurveyRequestId == surveyTask.Id && x.EndedAt == null, ct);
                    if (assignment is not null)
                    {
                        var eventId = Guid.NewGuid();
                        context.OutboxMessages.Add(RoadGuardSystem.BusinessObjects.Messaging.OutboxMessage.Create(eventId, "survey.dataset.assessed.v1", assessment.ReviewedAt, null,
                            JsonSerializer.Serialize(new
                            {
                                schemaVersion = 1,
                                eventId,
                                kind = "ASSESSED",
                                projectId = project,
                                sourceKind = "SurveyTask",
                                sourceId = surveyTask.Id,
                                originEventId = assessment.Id,
                                occurredAtUtc = assessment.ReviewedAt,
                                sourceRevisionId = assessment.Id,
                                responsibleUserId = assignment.OperatorUserId
                            }, JsonOptions)));
                    }
                }
                await context.SaveChangesAsync(ct);
                var record = new AssessmentRecord(assessment.Id, dataset, assessment.MethodVersion, actor, assessment.ReviewedAt, items, Convert.ToBase64String(assessment.RowVersion));
                return (assessment.Id, JsonSerializer.Serialize(new AssessmentOutcome("success", record)));
            }, token);
            return outcome.Status == IdempotencyOperationStatus.Conflict ? new("duplicate_request") : JsonSerializer.Deserialize<AssessmentOutcome>(outcome.OutcomeJson)!;
        }
        catch (AssessmentReject e) { context.ChangeTracker.Clear(); return new(e.Code); }
        catch (DbUpdateConcurrencyException) { context.ChangeTracker.Clear(); return new("concurrency_conflict"); }
    }

    public async Task<AssessmentOutcome> SelectAsync(Guid actor, Guid project, IReadOnlyList<BaselineItem> items, string reason,
        string key, string fingerprint, Guid? correlation, CancellationToken token)
    {
        try
        {
            var outcome = await idempotency.ExecuteAsync(actor, project, "BaselineSelected", key, fingerprint, async ct =>
            {
                var selection = BaselineSelection.Create(project, actor, reason.Trim(), DateTimeOffset.UtcNow);
                context.Set<BaselineSelection>().Add(selection);
                var selected = new List<SelectedBaselineItem>();
                var checkedDatasets = new HashSet<Guid>();
                foreach (var item in items)
                {
                    var source = await (from d in context.SurveyDataVersions.AsNoTracking()
                                         join s in context.Surveys.AsNoTracking() on d.SurveyId equals s.Id
                                         join a in context.Set<DatasetAssessment>().AsNoTracking() on d.Id equals a.DatasetId
                                         where d.Id == item.DatasetId && s.ProjectId == project && a.Id == item.AssessmentId && a.MethodVersion == "pm-evidence-review.v1"
                                         select d.SourceManifest).SingleOrDefaultAsync(ct);
                    if (source is null) throw new AssessmentReject("not_found");
                    if (checkedDatasets.Add(item.DatasetId) &&
                        (await SurveyVideoGpsChecks.ReadReviewAsync(context, item.DatasetId, source, ct)).BlockCode is { } gpsBlock)
                        throw new AssessmentReject(gpsBlock);
                    var eligible = await context.Set<DatasetAssessmentItem>().AsNoTracking().AnyAsync(a => a.AssessmentId == item.AssessmentId &&
                        a.RouteVersionId == item.RouteVersionId && a.SegmentSetId == item.SegmentSetId && a.SegmentId == item.SegmentId && a.TargetBand == item.TargetBand &&
                        a.PositionStatus == "PASS" && a.QualityStatus == "PASS" && a.CoverageStatus == "PASS", ct);
                    if (!eligible) throw new AssessmentReject("baseline_not_eligible");
                    var pointer = await context.Set<BaselineCurrentPointer>().SingleOrDefaultAsync(p => p.ProjectId == project && p.RouteVersionId == item.RouteVersionId &&
                        p.SegmentSetId == item.SegmentSetId && p.SegmentId == item.SegmentId && p.TargetBand == item.TargetBand, ct);
                    if (pointer?.SelectionId != item.ExpectedBaselineSelectionId) throw new AssessmentReject("baseline_selection_conflict");
                    var entry = BaselineSelectionItem.Create(selection.Id, item.DatasetId, item.AssessmentId, item.RouteVersionId, item.SegmentSetId, item.SegmentId, item.TargetBand);
                    context.Set<BaselineSelectionItem>().Add(entry);
                    if (pointer is null) context.Set<BaselineCurrentPointer>().Add(BaselineCurrentPointer.Create(project, entry)); else pointer.Select(entry.Id);
                    selected.Add(ToSelected(entry));
                }
                Audit(actor, selection.Id, "baseline_selected", correlation);
                await context.SaveChangesAsync(ct);
                var record = new BaselineRecord(selection.Id, selected, actor, selection.SelectedAt, Convert.ToBase64String(selection.RowVersion));
                return (selection.Id, JsonSerializer.Serialize(new AssessmentOutcome("success", Baseline: record)));
            }, token);
            return outcome.Status == IdempotencyOperationStatus.Conflict ? new("duplicate_request") : JsonSerializer.Deserialize<AssessmentOutcome>(outcome.OutcomeJson)!;
        }
        catch (AssessmentReject e) when (e.Code == "baseline_selection_conflict")
        { return await RecoverSelectionConflictAsync(actor, project, key, fingerprint, token); }
        catch (AssessmentReject e) { context.ChangeTracker.Clear(); return new(e.Code); }
        catch (DbUpdateConcurrencyException)
        { return await RecoverSelectionConflictAsync(actor, project, key, fingerprint, token); }
        catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 2601 or 2627 })
        { return await RecoverSelectionConflictAsync(actor, project, key, fingerprint, token); }
    }

    private async Task<AssessmentOutcome> RecoverSelectionConflictAsync(Guid actor, Guid project, string key, string fingerprint, CancellationToken token)
    {
        context.ChangeTracker.Clear();
        // A concurrent copy can commit the same command before this attempt observes a stale pointer.
        // Consult only that actor/project/key's durable receipt after the losing transaction rolls back.
        var receipt = await context.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(r =>
            r.ActorUserId == actor && r.ProjectId == project && r.Operation == "BaselineSelected" &&
            r.IdempotencyKey == key.Trim(), token);
        if (receipt is null) return new("baseline_selection_conflict");
        return receipt.RequestFingerprint == fingerprint
            ? JsonSerializer.Deserialize<AssessmentOutcome>(receipt.OutcomeJson)!
            : new("duplicate_request");
    }

    public async Task<BaselineRecord?> HistoryAsync(Guid project, Guid id, CancellationToken token)
    {
        var batch = await context.Set<BaselineSelection>().AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == project && x.Id == id, token);
        if (batch is null) return null;
        var entries = await context.Set<BaselineSelectionItem>().AsNoTracking().Where(x => x.BaselineSelectionId == batch.Id).OrderBy(x => x.Id).ToListAsync(token);
        return new(batch.Id, entries.Select(ToSelected).ToArray(), batch.SelectedBy, batch.SelectedAt, Convert.ToBase64String(batch.RowVersion));
    }
    public async Task<IReadOnlyList<SelectedBaselineItem>> CurrentAsync(Guid project, Guid? segmentSetId, CancellationToken token)
    {
        var rows = await (from p in context.Set<BaselineCurrentPointer>().AsNoTracking()
                          join i in context.Set<BaselineSelectionItem>().AsNoTracking() on p.SelectionId equals i.Id
                          where p.ProjectId == project && (!segmentSetId.HasValue || p.SegmentSetId == segmentSetId)
                          orderby p.SegmentId, p.TargetBand
                          select i).ToListAsync(token);
        return rows.Select(ToSelected).ToArray();
    }
    private void Audit(Guid actor, Guid id, string action, Guid? correlation) => context.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), actor, DateTimeOffset.UtcNow,
        action, "SurveyAssessment", id, null, "{}", "Manual survey evidence review", "anh01", correlation, []));
    private static AssessmentItem ToItem(DatasetAssessmentItem i) => new(i.RouteVersionId, i.SegmentSetId, i.SegmentId, i.TargetBand,
        i.PositionStatus, i.QualityStatus, i.CoverageStatus, i.Reason, JsonSerializer.Deserialize<AssessmentEvidence[]>(i.EvidenceJson) ?? []);
    private static SelectedBaselineItem ToSelected(BaselineSelectionItem i) => new(i.Id, i.RouteVersionId, i.SegmentSetId, i.SegmentId, i.TargetBand, i.DatasetId, i.AssessmentId);
    private static bool TryVersion(string version, out byte[] bytes)
    {
        try { bytes = Convert.FromBase64String(version); return bytes.Length == 8; }
        catch (FormatException) { bytes = []; return false; }
    }
    private sealed record AssessmentScope(Guid RouteVersionId, Guid SegmentSetId, Guid[] SegmentIds, string TargetBand);
    private sealed record SourceFile(Guid FileId);
    private sealed class AssessmentReject(string code) : Exception { public string Code { get; } = code; }
}
