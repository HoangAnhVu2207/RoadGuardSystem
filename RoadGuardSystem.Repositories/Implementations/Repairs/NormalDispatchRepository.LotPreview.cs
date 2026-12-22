using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Repairs;
namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class NormalDispatchRepository
{
    private DbSet<NormalRepairLot> Lots => db.Set<NormalRepairLot>();
    private DbSet<NormalRepairLotMember> LotMembers => db.Set<NormalRepairLotMember>();
    private Task<bool> IsLotItem(Guid item, CancellationToken ct)
        => LotMembers.AnyAsync(x => x.ItemId == item && x.Reserved, ct);

    private NormalLotOption[] Options(Guid project)
    {
        var now = clock.GetUtcNow();
        var projectRows = lotConfiguration?.GetSection($"NormalRepairLots:Projects:{project:D}:Options").Get<NormalLotOption[]>();
        var rows = projectRows is { Length: > 0 }
            ? projectRows
            : lotConfiguration?.GetSection("NormalRepairLots:DefaultOptions").Get<NormalLotOption[]>() ?? [];
        return rows.Where(x => x != null && Code(x.RoadPart) && Code(x.MethodCode) &&
            !string.IsNullOrWhiteSpace(x.RoadPartLabel) && !string.IsNullOrWhiteSpace(x.MethodLabel) &&
            !string.IsNullOrWhiteSpace(x.DefectTypeCode) && !string.IsNullOrWhiteSpace(x.ChecklistVersion) &&
            !string.IsNullOrWhiteSpace(x.Version) && x.EffectiveFrom <= now && now < x.EffectiveTo).ToArray();
    }

    private static decimal? Chainage(JsonElement facts, Guid route)
    {
        if (!facts.TryGetProperty("locationProof", out var proof) || proof.ValueKind != JsonValueKind.Object ||
            !proof.TryGetProperty("observedRouteVersionId", out var id) || id.ValueKind != JsonValueKind.String ||
            !id.TryGetGuid(out var version) || version != route ||
            !proof.TryGetProperty("observedChainageMeters", out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDecimal(out var meters) || meters < 0 || decimal.Round(meters, 3) != meters) return null;
        return meters;
    }

    private async Task<LotPreview> InspectLot(Guid project, Guid batchId, LotProposal? input, Guid? ownRevision, CancellationToken ct)
    {
        var batch = await db.Set<MeasurementBatch>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == batchId && x.ProjectId == project, ct);
        if (batch is null) Reject(404, "not_found");
        var version = Convert.ToBase64String(batch.RowVersion);
        var problems = new List<LotProblem>();
        var pins = new List<LotPin>();
        var diagnostics = new List<object>();
        var options = Options(project);
        var rows = await (from member in db.Set<MeasurementBatchItem>().AsNoTracking()
                          join task in db.FieldInspectionTasks.AsNoTracking() on member.FieldTaskId equals task.Id
                          join defect in db.Defects.AsNoTracking() on member.DefectId equals defect.Id
                          join route in db.RoadSectionVersions.AsNoTracking() on task.RoadSectionVersionId equals route.Id
                          where member.BatchId == batchId && task.ProjectId == project && defect.ProjectId == project && task.DefectId == defect.Id
                          orderby member.Id
                          select new { member, task, defect, route.IsCurrent, route.RoadSectionId, Version = EF.Property<byte[]>(defect, "RowVersion") }).ToArrayAsync(ct);
        if (input != null)
        {
            if (input.Members is null || input.Defaults is null || input.Members.Any(m => m is null) ||
                string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 200) Reject(400, "validation_error");
            if (input.MeasurementBatchVersion != version) Reject(412, "concurrency_conflict");
            if (input.Members.Length is < 2 or > 100) problems.Add(new(null, "GROUP_SIZE_INVALID"));
            if (input.Members.Select(x => x.DefectId).Distinct().Count() != input.Members.Length ||
                input.Members.Select(x => x.MeasurementBatchItemId).Distinct().Count() != input.Members.Length)
                Reject(400, "duplicate_lot_member");
            if (input.Members.Any(m => !rows.Any(x => x.member.Id == m.MeasurementBatchItemId &&
                x.task.Id == m.FieldTaskId && x.defect.Id == m.DefectId))) Reject(409, "lot_member_mismatch");
        }
        var tasks = rows.Select(x => x.task.Id).ToArray();
        var defects = rows.Select(x => x.defect.Id).ToArray();
        var fields = await db.FieldInspectionSubmissions.AsNoTracking().Where(s => s.ProjectId == project &&
            tasks.Contains(s.TaskId) && s.Readiness == "READY" && db.FieldInspectionReviews.Any(r => r.ProjectId == project &&
                r.SubmissionId == s.Id && r.TaskId == s.TaskId && r.Decision == "CONFIRM") &&
            !db.FieldInspectionSubmissions.Any(n => n.TaskId == s.TaskId && n.RootId == s.RootId && n.Revision > s.Revision))
            .ToArrayAsync(ct);
        var referrals = await (from r in db.Set<FieldPolicyNormalReferral>().AsNoTracking()
                               join point in db.Set<FieldPolicyPointExecution>().AsNoTracking() on r.PointId equals point.Id
                               where r.ProjectId == project && point.ProjectId == project && tasks.Contains(point.ParentTaskId) &&
                                   r.State == "ACCEPTED" && r.AssessmentId == point.LatestAssessmentId
                               select new { point.ParentTaskId, r }).ToArrayAsync(ct);
        var items = await db.RepairItems.AsNoTracking().Where(x => x.ProjectId == project && defects.Contains(x.DefectId) &&
            x.Mode == RepairMode.Normal && x.SupersededByItemId == null && x.State != RepairItemState.Cancelled)
            .Select(x => new { Item = x, Package = EF.Property<Guid?>(x, "PackageId"), Version = EF.Property<byte[]>(x, "RowVersion") }).ToArrayAsync(ct);
        var obligations = await db.RepairObligations.AsNoTracking().Include(x => x.Scope).Where(x => x.ProjectId == project &&
            defects.Contains(x.DefectId) && x.Kind == RepairObligationKind.FormalRepair).ToArrayAsync(ct);
        var owners = await db.Set<ObligationResponsibility>().AsNoTracking().Where(x => x.CurrentProjectId != project &&
            db.RepairObligations.Any(o => o.Id == x.ObligationId && defects.Contains(o.DefectId))).Select(x => x.ObligationId).ToArrayAsync(ct);
        var contexts = await db.Set<NormalGroupingContext>().AsNoTracking().Where(x => x.ProjectId == project &&
            defects.Contains(x.DefectId)).OrderByDescending(x => x.Revision).ToArrayAsync(ct);
        var groups = await db.Set<NormalDispatchGroupMember>().AsNoTracking().Where(x => x.ProjectId == project &&
            defects.Contains(x.DefectId) && x.ActiveReservation).ToArrayAsync(ct);
        var reservations = await LotMembers.AsNoTracking().Where(x => x.Reserved && x.RevisionId != ownRevision &&
            defects.Contains(x.DefectId)).Select(x => x.DefectId).ToArrayAsync(ct);
        var itemPins = await db.Set<FieldPolicyNormalPlanSource>().AsNoTracking().Where(x => x.ProjectId == project &&
            defects.Contains(x.DefectId)).ToArrayAsync(ct);
        foreach (var row in rows)
        {
            var task = row.task;
            var defect = row.defect;
            var id = row.member.Id;
            var m = input?.Members.SingleOrDefault(x => x.MeasurementBatchItemId == id);
            if (input != null && m == null) continue;
            void Block(string code) => problems.Add(new(id, code));
            var sources = new List<LotSource>();
            foreach (var field in fields.Where(x => x.TaskId == task.Id))
            {
                var facts = JsonSerializer.Deserialize<JsonElement>(field.PayloadJson, Json);
                sources.Add(new("FIELD_SUBMISSION", field.Id, field.ContentHash, null, Chainage(facts, task.RoadSectionVersionId), facts));
            }
            foreach (var pair in referrals.Where(x => x.ParentTaskId == task.Id && x.r.DefectId == defect.Id))
            {
                var r = pair.r;
                var pin = new PointMeasuredSource("POINT_MEASUREMENT", r.Id, Convert.ToBase64String(r.RowVersion), r.ContentHash);
                var accepted = await AcceptedPointMeasurementSource.ReadAsync(db, project, defect.Id, pin, ct);
                if (accepted == null) { Block("ACCEPTED_MEASUREMENT_SOURCE_INVALID"); continue; }
                var facts = JsonSerializer.SerializeToElement(accepted.Assessment.Facts, Json);
                sources.Add(new(pin.Kind, r.Id, pin.ContentHash, pin.Version, Chainage(facts, task.RoadSectionVersionId),
                    JsonSerializer.SerializeToElement(new { accepted.Assessment.Facts, accepted.Assessment.Photos }, Json)));
            }
            var matches = items.Where(x => x.Item.DefectId == defect.Id && (m?.ItemId == null || m.ItemId == x.Item.Id)).ToArray();
            var existing = matches.Length == 1 ? matches[0] : null;
            var item = existing?.Item;
            var obligation = obligations.SingleOrDefault(x => x.Id == item?.ObligationId);
            var context = contexts.FirstOrDefault(x => x.ItemId == item?.Id);
            var group = groups.FirstOrDefault(x => x.ItemId == item?.Id);
            var itemVersion = existing == null ? null : Convert.ToBase64String(existing.Version);
            diagnostics.Add(new
            {
                batchItemId = id,
                fieldTaskId = task.Id,
                defectId = defect.Id,
                defectStatus = defect.Status.ToString(),
                measurementBatchVersion = version,
                sources,
                itemId = item?.Id,
                itemVersion,
                existing?.Package,
                obligationId = obligation?.Id,
                item?.ApprovedPlanHash,
                context,
                groupId = group?.GroupId,
                item?.CurrentBindingId,
                task.MeasurementScope
            });
            if (defect.Status != DefectStatus.Verified) Block("DEFECT_NOT_VERIFIED");
            if (!row.IsCurrent || defect.RoadSectionVersionId != task.RoadSectionVersionId) Block("ROUTE_CONTEXT_CHANGED");
            if (reservations.Contains(defect.Id) || group != null) Block("REPAIR_SCOPE_ALREADY_RESERVED");
            if (matches.Length > 1) Block("MULTIPLE_NORMAL_SCOPES_REQUIRE_EXPLICIT_SELECTION");
            if (m?.ItemId != null && item == null || m?.ItemVersion != null && m.ItemVersion != itemVersion) Block("ITEM_VERSION_CHANGED");
            if (item != null && (item.CurrentBindingId != null || item.State is not (RepairItemState.AwaitingApproval or RepairItemState.ReadyToAssign)))
                Block("ITEM_ALREADY_ASSIGNED");
            if (item != null && (obligation == null || obligation.CurrentRepairItemId != item.Id || obligation.IsResolved ||
                owners.Contains(item.ObligationId))) Block("OBLIGATION_CHANGED");
            if (item == null && obligations.Any(x => x.DefectId == defect.Id)) Block("EXISTING_OBLIGATION_REQUIRES_SELECTION");
            if (input == null && context == null) Block("GROUPING_CONTEXT_MISSING");
            if (input == null && (context?.RoadPart == null || context.MethodCode == null)) Block("METHOD_OR_ROAD_PART_MISSING");
            var choices = sources.Where(x => m?.SourceId == null || m.SourceId == x.Id).ToArray();
            if (choices.Length != 1) { Block(sources.Count == 0 ? "MEASUREMENT_NOT_CONFIRMED" : "MEASUREMENT_SELECTION_REQUIRED"); continue; }
            var source = choices[0];
            if (m?.SourceHash != null && source.ContentHash != m.SourceHash) Block("MEASUREMENT_HASH_CHANGED");
            if (!source.ChainageMeters.HasValue) Block("CHAINAGE_UNAVAILABLE");
            if (input == null || m == null) continue;
            var plan = new LotPlan(m.Overrides?.RoadPart ?? input.Defaults.RoadPart, m.Overrides?.MethodCode ?? input.Defaults.MethodCode,
                m.Overrides?.RepairPlan ?? input.Defaults.RepairPlan, m.Overrides?.ChecklistVersion ?? input.Defaults.ChecklistVersion,
                m.Overrides?.IsUrgent ?? input.Defaults.IsUrgent ?? false);
            if (plan.IsUrgent == true || context?.IsUrgent == true) Block("URGENT_SEPARATE_COORDINATION");
            if (string.IsNullOrWhiteSpace(plan.RepairPlan) || plan.RepairPlan.Length > 2000 || string.IsNullOrWhiteSpace(plan.ChecklistVersion) ||
                plan.ChecklistVersion.Length > 200) Block("PLAN_REQUIRED");
            var available = options.Where(x => x.DefectTypeCode == defect.DefectTypeCode && x.RoadPart == plan.RoadPart &&
                x.MethodCode == plan.MethodCode && x.ChecklistVersion == plan.ChecklistVersion).ToArray();
            if (available.Length != 1) { Block(options.Length == 0 ? "CATALOG_UNAVAILABLE" : "METHOD_OR_ROAD_PART_MISSING"); continue; }
            var old = obligation?.Scope;
            var scope = m.Scope ?? (old == null ? null : new RepairActualScopeData(old.PhysicalRoadId, task.RoadSectionVersionId,
                task.SegmentSetId, task.LayoutRevisionId, task.SlabId, old.From, old.To, old.OffsetFrom, old.OffsetTo));
            if (scope == null) { Block("SCOPE_REQUIRED"); continue; }
            if (scope.PhysicalRoadId != row.RoadSectionId || scope.RouteVersionId != task.RoadSectionVersionId ||
                scope.SegmentSetId != task.SegmentSetId || scope.LayoutRevisionId != task.LayoutRevisionId || scope.SlabId != task.SlabId ||
                scope.FromMeters < 0 || scope.ToMeters <= scope.FromMeters || scope.OffsetToMeters <= scope.OffsetFromMeters ||
                source.ChainageMeters < scope.FromMeters || source.ChainageMeters > scope.ToMeters ||
                old != null && (old.From != scope.FromMeters || old.To != scope.ToMeters || old.OffsetFrom != scope.OffsetFromMeters ||
                    old.OffsetTo != scope.OffsetToMeters || old.PhysicalRoadId != scope.PhysicalRoadId))
                Block("APPROVED_SCOPE_CHANGED");
            if (item != null)
            {
                var linked = itemPins.SingleOrDefault(x => x.ItemId == item.Id);
                if (item.RepairPlan != plan.RepairPlan || item.ChecklistVersion != plan.ChecklistVersion ||
                    (source.Kind == "POINT_MEASUREMENT" ? linked?.MeasuredSourceId != source.Id : linked != null))
                    Block("APPROVED_SCOPE_CHANGED");
            }
            pins.Add(new(id, defect.Id, task.Id, Convert.ToBase64String(task.RowVersion), Convert.ToBase64String(row.Version),
                existing?.Package, item?.Id, itemVersion, context?.Id, source, scope, plan, available[0]));
        }
        var partitions = new List<Guid[]>();
        foreach (var g in pins.GroupBy(x => new
        {
            x.Scope.PhysicalRoadId,
            x.Scope.RouteVersionId,
            x.Scope.SegmentSetId,
            x.Scope.LayoutRevisionId,
            x.Scope.SlabId,
            x.Plan.RoadPart,
            x.Plan.MethodCode,
            rows.Single(r => r.task.Id == x.TaskId).task.CrsProfileRevisionId
        }))
        {
            var sorted = g.Where(x => x.Source.ChainageMeters.HasValue).OrderBy(x => x.Source.ChainageMeters).ToArray();
            for (int i = 0; i < sorted.Length;)
            {
                var first = i++;
                while (i < sorted.Length && i - first < 100 && sorted[i].Source.ChainageMeters - sorted[first].Source.ChainageMeters <= RepairGrouping.MaximumSpanMeters) i++;
                partitions.Add(sorted[first..i].Select(x => x.BatchItemId).ToArray());
            }
        }
        if (partitions.Count > 1) problems.Add(new(null, pins.Max(x => x.Source.ChainageMeters) - pins.Min(x => x.Source.ChainageMeters) > 100
            ? "GROUP_SPAN_EXCEEDED" : "GROUP_INCOMPATIBLE"));
        return new(RoadCoverageResolver.Hash(new { project, batchId, version, pins, input?.Name }), pins.ToArray(),
            problems.ToArray(), partitions.ToArray(), diagnostics.ToArray());
    }
}
