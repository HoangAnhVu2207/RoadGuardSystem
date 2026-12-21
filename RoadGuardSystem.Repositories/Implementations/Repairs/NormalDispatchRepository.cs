using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class NormalDispatchRepository(RoadGuardDbContext db, IdempotencyOperationService receipts,
    IRepairAssignmentTransactionAdapter assignments, TimeProvider clock, Microsoft.Extensions.Configuration.IConfiguration? lotConfiguration = null) : INormalDispatchRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed class Rejected(int status, string code, LotProblem[]? problems = null) : Exception { public RepairWorkflowResult Result { get; } = new(status, code, Value: problems); }
    private sealed record Saved(Guid Id, int Status, object Value, string? Version);
    [DoesNotReturn] private static void Reject(int status, string code) => throw new Rejected(status, code);
    private async Task Authority(Guid actor, UserRoleCode role, Guid project, CancellationToken token, bool requireActive = false)
    {
        await Anh02ReceiptAuthority.LockAsync(db, actor, project, token);
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(actor, role, token) ||
            role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor or UserRoleCode.RepairCrew) ||
            role != UserRoleCode.Supervisor && !await db.ProjectMembers.AnyAsync(x => x.ProjectId == project && x.UserId == actor &&
                x.RoleCode == role && x.Status == ProjectMemberStatus.Active && x.ValidFrom <= day && (x.ValidTo == null || x.ValidTo >= day), token)) Reject(403, "access_forbidden");
        if (!await db.Projects.AnyAsync(x => x.Id == project, token)) Reject(404, "not_found");
        if (requireActive && !await db.Projects.AnyAsync(x => x.Id == project && x.Status == ProjectStatus.Active, token)) Reject(409, "project_not_active");
    }
    private async Task<RepairWorkflowResult> Read(Guid actor, UserRoleCode role, Guid project,
        Func<CancellationToken, Task<RepairWorkflowResult>> read, CancellationToken token)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                await Authority(actor, role, project, token); var result = await read(token); await tx.CommitAsync(token); return result;
            });
        }
        catch (Rejected denial) { db.ChangeTracker.Clear(); return denial.Result; }
    }
    private async Task<RepairWorkflowResult> Write(Guid actor, UserRoleCode role, UserRoleCode required, Guid project,
        string operation, string key, object body, Func<CancellationToken, Task> guard,
        Func<CancellationToken, Task<Saved>> apply, CancellationToken token)
    {
        if (role != required) return new(403, "access_forbidden");
        async Task Guard(CancellationToken ct) { await Authority(actor, role, project, ct, requireActive: true); await guard(ct); }
        try
        {
            var result = await receipts.ExecuteSerializableAsync(actor, project, "normal.dispatch." + operation + ".v1", key,
                RoadCoverageResolver.Hash(body), async ct =>
                {
                    await Guard(ct); var outcome = await apply(ct); await db.SaveChangesAsync(ct);
                    return (outcome.Id, JsonSerializer.Serialize(outcome, Json));
                }, token, receiptAccessGuard: Guard);
            if (result.Status == IdempotencyOperationStatus.Conflict) return new(409, "idempotency_key_reused");
            var saved = JsonSerializer.Deserialize<Saved>(result.OutcomeJson, Json)!;
            return new(saved.Status, Value: saved.Value, Version: saved.Version, Replayed: result.Status == IdempotencyOperationStatus.Replayed);
        }
        catch (Rejected denial) { db.ChangeTracker.Clear(); return denial.Result; }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new(409, "concurrency_conflict"); }
    }
    private void Audit(Guid actor, string kind, Guid id, object facts, string reason)
        => db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), actor, clock.GetUtcNow(), kind, "NormalDispatchGroup", id,
            null, JsonSerializer.Serialize(facts, Json), reason, "normal.dispatch.v1", id, ["coordination"]));

    private async Task<RepairItem> Item(Guid project, Guid package, Guid item, CancellationToken token)
    {
        var current = await db.RepairItems.FromSqlInterpolated($"SELECT * FROM [RepairItems] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={item}")
            .SingleOrDefaultAsync(x => x.ProjectId == project && EF.Property<Guid?>(x, "PackageId") == package, token);
        if (current is null) Reject(404, "not_found");
        if (await db.Set<ObligationResponsibility>().AnyAsync(x => x.ObligationId == current.ObligationId && x.CurrentProjectId != project, token))
            Reject(409, "normal_group_responsibility_changed");
        return current;
    }
    private string ItemVersion(RepairItem item) => Convert.ToBase64String(db.Entry(item).Property<byte[]>("RowVersion").CurrentValue!);
    private static bool Code(string value) => !string.IsNullOrEmpty(value) && value.Length <= 80 &&
        value.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' or '.');

    private sealed record GroupingMeasurementLocation(string PayloadJson, Guid RoadSectionVersionId,
        Guid? SegmentSetId, Guid? LayoutRevisionId, string? SlabId, Guid? CrsProfileRevisionId);

    public Task<RepairWorkflowResult> ContextAsync(Guid actor, UserRoleCode role, Guid project, Guid packageId, Guid itemId,
        NormalGroupingContextInput input, string key, string itemVersion, CancellationToken token)
        => Write(actor, role, UserRoleCode.Supervisor, project, "context", key, new { packageId, itemId, input, itemVersion },
            async ct => { await Item(project, packageId, itemId, ct); }, async ct =>
            {
                if (await IsLotItem(itemId, ct)) Reject(409, "normal_lot_reserved");
                return await ContextCore(actor, project, packageId, itemId, input, itemVersion, ct);
            }, token);

    private async Task<Saved> ContextCore(Guid actor, Guid project, Guid packageId, Guid itemId, NormalGroupingContextInput input, string itemVersion, CancellationToken ct)
    {
                var item = await Item(project, packageId, itemId, ct);
                if (ItemVersion(item) != itemVersion) Reject(409, "concurrency_conflict");
                if (item.Mode != RepairMode.Normal || item.State != RepairItemState.ReadyToAssign || item.ApprovedBy is null ||
                    item.ApprovedPlanHash != item.ProposalPlanHash) Reject(409, "normal_approved_plan_required");
                if (!Code(input.RoadPart) || !Code(input.MethodCode) || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 1000)
                    Reject(400, "validation_error");
                if (await db.Set<NormalDispatchGroupMember>().AnyAsync(x => x.ItemId == itemId && x.ActiveReservation, ct)) Reject(409, "normal_item_reserved");
                var previous = await db.Set<NormalGroupingContext>().Where(x => x.ItemId == itemId).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
                if (previous?.Id != input.ExpectedLatestContextId) Reject(409, "concurrency_conflict");
                if (input.MeasuredSource is not null && (input.SourceSubmissionId != Guid.Empty || !string.IsNullOrEmpty(input.SourceHash)) ||
                    input.MeasuredSource is null && input.SourceSubmissionId == Guid.Empty)
                    Reject(400, "measurement_source_ambiguous");
                var source = await (from submission in db.FieldInspectionSubmissions.AsNoTracking()
                                    join task in db.FieldInspectionTasks.AsNoTracking() on submission.TaskId equals task.Id
                                    where submission.Id == input.SourceSubmissionId && submission.ProjectId == project && task.ProjectId == project &&
                                        task.DefectId == item.DefectId && submission.ContentHash == input.SourceHash && submission.Readiness == "READY" &&
                                        db.FieldInspectionReviews.Any(review => review.SubmissionId == submission.Id && review.ProjectId == project &&
                                            review.TaskId == task.Id && review.Decision == "CONFIRM")
                                    select new GroupingMeasurementLocation(submission.PayloadJson, task.RoadSectionVersionId,
                                        task.SegmentSetId, task.LayoutRevisionId, task.SlabId, task.CrsProfileRevisionId)).SingleOrDefaultAsync(ct);
                if (input.MeasuredSource is { } measured)
                {
                    var accepted = await AcceptedPointMeasurementSource.ReadAsync(db, project, item.DefectId, measured, ct);
                    if (accepted is null) Reject(409, "accepted_measurement_source_required");
                    source = new(JsonSerializer.Serialize(new { accepted.Assessment.Facts.LocationProof }, Json),
                        accepted.RouteVersionId, accepted.SegmentSetId, accepted.LayoutRevisionId, accepted.SlabId,
                        accepted.CrsProfileRevisionId);
                }
                if (source is null) Reject(409, "accepted_measurement_source_required");
                using var json = JsonDocument.Parse(source.PayloadJson);
                decimal meters = 0;
                if (!json.RootElement.TryGetProperty("locationProof", out var proof) || proof.ValueKind != JsonValueKind.Object ||
                    !proof.TryGetProperty("observedRouteVersionId", out var route) || route.ValueKind != JsonValueKind.String ||
                    !route.TryGetGuid(out var routeId) || routeId != source.RoadSectionVersionId ||
                    !proof.TryGetProperty("observedChainageMeters", out var chainage) || chainage.ValueKind != JsonValueKind.Number || !chainage.TryGetDecimal(out meters) ||
                    meters < 0 || decimal.Round(meters, 3) != meters) Reject(409, "normal_group_chainage_unavailable");
                var obligation = await db.RepairObligations.AsNoTracking().Include(x => x.Scope).SingleAsync(x => x.Id == item.ObligationId, ct);
                var frame = "h4-frame-v1:" + RoadCoverageResolver.Hash(new
                {
                    routeVersionId = source.RoadSectionVersionId,
                    source.SegmentSetId,
                    source.LayoutRevisionId,
                    source.SlabId,
                    crsProfileRevisionId = source.CrsProfileRevisionId
                });
                if (frame != obligation.Scope.LocationVersion) Reject(409, "normal_group_source_frame_mismatch");
                if (meters < obligation.Scope.From || meters > obligation.Scope.To) Reject(409, "normal_group_chainage_scope_mismatch");
                var context = new NormalGroupingContext(Guid.NewGuid(), project, packageId, itemId, item.DefectId,
                    (previous?.Revision ?? 0) + 1, obligation.Scope.PhysicalRoadId, source.RoadSectionVersionId, input.MeasuredSource is null ? input.SourceSubmissionId : null,
                    input.MeasuredSource?.ContentHash ?? input.SourceHash, meters, input.RoadPart, input.MethodCode, item.ApprovedPlanHash!, input.IsUrgent, actor, clock.GetUtcNow(), input.MeasuredSource?.Id, input.MeasuredSource?.Version);
                db.Add(context); Audit(actor, "normal_group_context_declared", context.Id, context, input.Reason);
                return new Saved(context.Id, 201, context, RoadCoverageResolver.Hash(context));
    }

    private async Task<NormalGroupCandidateFact[]> Candidates(Guid project, CancellationToken token)
    {
        var rows = await (from item in db.RepairItems.AsNoTracking()
                          join obligation in db.RepairObligations.AsNoTracking() on item.ObligationId equals obligation.Id
                          join defect in db.Defects.AsNoTracking() on item.DefectId equals defect.Id
                          where item.ProjectId == project && defect.ProjectId == project && item.Mode == RepairMode.Normal &&
                              item.SupersededByItemId == null && obligation.CurrentRepairItemId == item.Id &&
                              !db.Set<ObligationResponsibility>().Any(owner => owner.ObligationId == item.ObligationId && owner.CurrentProjectId != project) &&
                              obligation.EffectiveResolutionDecisionId == null && obligation.SafetyResolutionId == null
                          select new
                          {
                              Item = item,
                              Version = EF.Property<byte[]>(item, "RowVersion"),
                              Scope = obligation.Scope,
                              defect.Status,
                              defect.RoadSectionVersionId,
                              Package = EF.Property<Guid?>(item, "PackageId")
                          }).Take(10001).ToArrayAsync(token);
        if (rows.Length > 10000) Reject(409, "normal_group_inventory_too_large");
        var contexts = await db.Set<NormalGroupingContext>().AsNoTracking().Where(x => x.ProjectId == project &&
            !db.Set<NormalGroupingContext>().Any(next => next.ItemId == x.ItemId && next.Revision > x.Revision)).ToDictionaryAsync(x => x.ItemId, token);
        var invalidPointContexts = new HashSet<Guid>();
        foreach (var context in contexts.Values.Where(x => x.MeasuredSourceId is not null))
            if (await AcceptedPointMeasurementSource.ReadAsync(db, project, context.DefectId,
                new("POINT_MEASUREMENT", context.MeasuredSourceId!.Value, context.MeasuredSourceVersion!, context.SourceHash), token) is null)
                invalidPointContexts.Add(context.Id);
        var reserved = await db.Set<NormalDispatchGroupMember>().Where(x => x.ProjectId == project && x.ActiveReservation).Select(x => x.ItemId).ToArrayAsync(token);
        return rows.Where(x => x.Package.HasValue).Select(row =>
        {
            var context = contexts.GetValueOrDefault(row.Item.Id);
            var contextCurrent = context is not null && !invalidPointContexts.Contains(context.Id) && context.ApprovedPlanHash == row.Item.ApprovedPlanHash && context.RouteVersionId == row.RoadSectionVersionId;
            return new NormalGroupCandidateFact(row.Package!.Value, row.Item.Id, Convert.ToBase64String(row.Version), context,
                new(row.Item.DefectId, project, row.Scope.PhysicalRoadId, row.RoadSectionVersionId ?? Guid.Empty,
                    contextCurrent ? context!.RoadPart : null, contextCurrent ? context!.MethodCode : null, contextCurrent ? context!.ChainageMeters : null,
                    Convert.ToBase64String(row.Version), row.Status == DefectStatus.Verified,
                    reserved.Contains(row.Item.Id) || row.Item.State != RepairItemState.ReadyToAssign || row.Item.CurrentBindingId != null,
                    context?.IsUrgent ?? false, row.Scope.LocationVersion));
        }).ToArray();
    }
    public Task<RepairWorkflowResult> CandidatesAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token)
        => role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) ? Task.FromResult(new RepairWorkflowResult(403, "access_forbidden")) :
            Read(actor, role, project, async ct =>
            {
                if (!await db.Projects.AnyAsync(x => x.Id == project && x.Status == ProjectStatus.Active, ct)) Reject(409, "project_not_active");
                var facts = await Candidates(project, ct);
                var unambiguous = facts.GroupBy(x => x.Grouping.DefectId).Where(x => x.Count() == 1).Select(x => x.Single()).ToArray();
                var suggestions = RepairGrouping.Suggest(unambiguous.Select(x => x.Grouping));
                var exclusions = facts.GroupBy(x => x.Grouping.DefectId).Where(x => x.Count() > 1)
                    .Select(x => new RepairGroupingExclusion(x.Key, "MULTIPLE_NORMAL_SCOPES_REQUIRE_EXPLICIT_SELECTION"));
                return new(200, Value: new NormalGroupCandidatesFact(facts, suggestions with { Exclusions = suggestions.Exclusions.Concat(exclusions).ToArray() }));
            }, token);
}
