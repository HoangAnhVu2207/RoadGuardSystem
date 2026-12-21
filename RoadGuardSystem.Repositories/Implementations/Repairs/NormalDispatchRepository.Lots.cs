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
    private static LotSnapshot Snapshot(NormalRepairLot lot) => JsonSerializer.Deserialize<LotSnapshot>(lot.Snapshot, Json)!;
    private static string VersionOfLot(NormalRepairLot lot) => Convert.ToBase64String(lot.RowVersion);
    private bool LotsEnabled => lotConfiguration?.GetValue<bool>("Features:NormalRepairLotsEnabled") == true;

    public async Task<RepairWorkflowResult> LotAsync(LotCommand command, CancellationToken token)
    {
        var c = command;
        if (c.Role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor)) return new(403, "access_forbidden");
        if (c.Action is "preview" or "options" or "list" or "detail" or "reconcile")
        {
            if (c.Action == "preview" && c.Role != UserRoleCode.ProjectManager) return new(403, "access_forbidden");
            return await Read(c.Actor, c.Role, c.Project, ct => ReadLot(c, ct), token);
        }
        var required = c.Action is "approve" or "return" ? UserRoleCode.Supervisor : UserRoleCode.ProjectManager;
        try
        {
            return await Write(c.Actor, c.Role, required, c.Project, "lot." + c.Action, c.Key,
                new { c.LotId, c.Version, c.Input }, _ => Task.CompletedTask, ct => WriteLot(c, ct), token);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        {
            db.ChangeTracker.Clear();
            return new(409, "lot_reservation_conflict");
        }
    }

    private async Task<RepairWorkflowResult> ReadLot(LotCommand c, CancellationToken ct)
    {
        if (c.Action == "options") return new(200, Value: Options(c.Project));
        if (c.Input is LotProposal p)
        {
            if (!LotsEnabled) return new(404, "feature_disabled");
            return new(200, Value: await InspectLot(c.Project, p.MeasurementBatchId, p, null, ct));
        }
        if (c.Input is Guid batch) return new(200, Value: await InspectLot(c.Project, batch, null, null, ct));
        var filter = (LotRead)c.Input;
        if (filter.Limit is < 1 or > 50 || filter.AfterId == Guid.Empty || filter.Revision is <= 0 ||
            filter.State is not (null or "PENDING_APPROVAL" or "REVISION_REQUIRED" or "READY_TO_DISPATCH" or "DISPATCHED" or "IN_PROGRESS" or "COMPLETED" or "CANCELLED" or "COMPLETION_INVALIDATED"))
            return new(400, "validation_error");
        var q = Lots.AsNoTracking().Where(x => x.ProjectId == c.Project);
        if (c.LotId is Guid id)
        {
            if (filter.Revision.HasValue) q = q.Where(x => x.Revision == filter.Revision);
            var row = await q.Where(x => x.LotId == id).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
            if (row == null) return new(404, "not_found");
            var detail = await DescribeLot(c, row, ct);
            return new(200, Value: detail, Version: detail.Version);
        }
        q = q.Where(x => !Lots.Any(n => n.LotId == x.LotId && n.Revision > x.Revision));
        if (filter.MeasurementBatchId is Guid b) q = q.Where(x => x.BatchId == b);
        if (filter.State is "PENDING_APPROVAL" or "REVISION_REQUIRED") q = q.Where(x => x.State == filter.State);
        var page = new List<LotDetail>();
        Guid? after = filter.AfterId;
        while (page.Count <= filter.Limit)
        {
            var chunk = await (after.HasValue ? q.Where(x => x.LotId.CompareTo(after.Value) > 0) : q)
                .OrderBy(x => x.LotId).Take(filter.Limit + 1).ToArrayAsync(ct);
            if (chunk.Length == 0) break;
            foreach (var row in chunk)
            {
                after = row.LotId;
                var detail = await DescribeLot(c, row, ct);
                if (filter.State == null || detail.State == filter.State) page.Add(detail with { Members = [], Tasks = [] });
                if (page.Count > filter.Limit) break;
            }
        }
        return new(200, Value: new LotPage(page.Take(filter.Limit).ToArray(), page.Count > filter.Limit ? page[filter.Limit - 1].LotId : null, filter.Limit));
    }

    private async Task<LotDetail> DescribeLot(LotCommand c, NormalRepairLot row, CancellationToken ct)
    {
        var snap = Snapshot(row);
        var state = row.State;
        NormalGroupFact? group = null;
        var reasons = new List<LotProblem>();
        if (row.GroupId is Guid id)
        {
            var g = await db.Set<NormalDispatchGroup>().AsNoTracking().SingleAsync(x => x.Id == id && x.ProjectId == c.Project, ct);
            group = await View(c.Actor, c.Role, g, ct);
            if (group.State != "PLANNED") state = group.State;
            else if (row.IntentId.HasValue && group.Members.Any(m => m.State != "Assigned")) state = "IN_PROGRESS";
            if (state == "READY_TO_DISPATCH")
                reasons.AddRange(await CheckReady(row, group, ct));
        }
        var tasks = group?.Members ?? [];
        var actions = new List<string>();
        if (!c.LotId.HasValue || !await Lots.AnyAsync(x => x.LotId == row.LotId && x.Revision > row.Revision, ct))
        {
            if (state == "PENDING_APPROVAL" && c.Role == UserRoleCode.Supervisor) actions.AddRange(["approve", "request-revision"]);
            if (state == "REVISION_REQUIRED" && c.Role == UserRoleCode.ProjectManager && LotsEnabled) actions.Add("revise");
            if (state == "READY_TO_DISPATCH" && reasons.Count == 0 && c.Role == UserRoleCode.ProjectManager) actions.Add("dispatch");
        }
        var taskIds = tasks.Where(x => x.TaskId.HasValue).Select(x => x.TaskId!.Value).ToArray();
        var returned = taskIds.Length == 0 ? Array.Empty<Guid>() : await db.FieldInspectionTasks.AsNoTracking()
            .Where(x => x.ProjectId == row.ProjectId && taskIds.Contains(x.Id) && x.Status == FieldInspectionTaskStatus.SupplementRequired &&
                x.RepairItemId != null).OrderBy(x => x.Id).Select(x => x.RepairItemId!.Value).ToArrayAsync(ct);
        var version = RoadCoverageResolver.Hash(new { row = VersionOfLot(row), group = group?.Version, returned });
        return new(row.LotId, row.Revision, row.BatchId, snap.Proposal.Name, state, row.SubmittedBy, row.SubmittedAt,
            row.ReviewedBy, row.ReviewedAt, row.Decision == null ? null : JsonSerializer.Deserialize<JsonElement>(row.Decision, Json),
            row.GroupId, row.IntentId, snap.Members.Length, tasks.Length, tasks.Count(x => x.TaskId.HasValue),
            tasks.Count(x => x.State is "Submitted" or "Reviewed" or "Confirmed" || returned.Contains(x.ItemId)), group?.ConfirmedCount ?? 0,
            actions.ToArray(), reasons.ToArray(), snap.Members, tasks, returned, version);
    }

    private async Task<Saved> WriteLot(LotCommand c, CancellationToken ct)
    {
        NormalRepairLot? previous = null;
        if (c.LotId is Guid id)
        {
            previous = await Lots.FromSqlInterpolated($"SELECT * FROM [NormalRepairLots] WITH (UPDLOCK,HOLDLOCK) WHERE [LotId]={id}")
                .Where(x => x.ProjectId == c.Project).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
            if (previous == null) Reject(404, "not_found");
            if ((await DescribeLot(c, previous, ct)).Version != c.Version) Reject(412, "concurrency_conflict");
        }
        NormalRepairLot row;
        if (c.Input is LotProposal proposal)
        {
            if (!LotsEnabled) Reject(404, "feature_disabled");
            if (previous != null && (previous.State != "REVISION_REQUIRED" || previous.BatchId != proposal.MeasurementBatchId))
                Reject(409, "invalid_state_transition");
            var preview = await InspectLot(c.Project, proposal.MeasurementBatchId, proposal, null, ct);
            EnsureCurrent(preview, proposal);
            row = new NormalRepairLot
            {
                Id = Guid.NewGuid(),
                ProjectId = c.Project,
                LotId = previous?.LotId ?? Guid.NewGuid(),
                BatchId = proposal.MeasurementBatchId,
                Revision = (previous?.Revision ?? 0) + 1,
                SubmittedAt = clock.GetUtcNow(),
                SubmittedBy = c.Actor,
                Snapshot = JsonSerializer.Serialize(new LotSnapshot(proposal, preview.Members), Json)
            };
            Lots.Add(row);
            LotMembers.AddRange(preview.Members.Select(x => new NormalRepairLotMember
            {
                RevisionId = row.Id,
                BatchItemId = x.BatchItemId,
                DefectId = x.DefectId,
                ItemId = x.ItemId
            }));
        }
        else
        {
            row = previous ?? throw new Rejected(404, "not_found");
            if (c.Input is LotDispatch dispatch) return await DispatchLot(c, row, dispatch, ct);
            if (row.State != "PENDING_APPROVAL") Reject(409, "invalid_state_transition");
            var decision = (LotDecision)c.Input;
            if (string.IsNullOrWhiteSpace(decision.Reason) || decision.Reason.Length > 1000) Reject(400, "validation_error");
            var members = await LotMembers.Where(x => x.RevisionId == row.Id).OrderBy(x => x.DefectId).ToArrayAsync(ct);
            if (decision.AffectedMemberIds?.Any(m => c.Action != "return" || members.All(x => x.BatchItemId != m)) == true)
                Reject(400, "validation_error");
            Guid? group = null;
            if (c.Action == "return")
            {
                foreach (var member in members) member.Reserved = false;
            }
            else group = await ApproveLot(c, row, members, decision, ct);
            row.Decide(c.Actor, clock.GetUtcNow(), JsonSerializer.Serialize(decision, Json), group);
        }
        Audit(c.Actor, "normal_lot_" + c.Action, row.LotId, new { row.Id, row.Revision, row.GroupId, row.BatchId }, "NORMAL lot revision");
        await db.SaveChangesAsync(ct);
        var result = await DescribeLot(c, row, ct);
        if (row.State == "READY_TO_DISPATCH" && result.BlockingReasons.Length > 0)
            throw new Rejected(409, "lot_not_ready", result.BlockingReasons);
        return new(row.Id, 201, result, result.Version);
    }

    private static void EnsureCurrent(LotPreview preview, LotProposal proposal)
    {
        if (preview.BlockingReasons.Length > 0) throw new Rejected(409, "lot_blocked", preview.BlockingReasons);
        if (preview.PreviewHash != proposal.PreviewHash) Reject(409, "approved_scope_changed");
    }

    private async Task<Guid> ApproveLot(LotCommand c, NormalRepairLot row, NormalRepairLotMember[] members, LotDecision decision, CancellationToken ct)
    {
        var snap = Snapshot(row);
        EnsureCurrent(await InspectLot(row.ProjectId, row.BatchId, snap.Proposal, row.Id, ct), snap.Proposal);
        if (assignments is not RepairWorkflowRepository native) throw new InvalidOperationException("Native repair transaction adapter required.");
        var selection = new List<NormalGroupSelection>();
        foreach (var m in members)
        {
            var pin = snap.Members.Single(x => x.BatchItemId == m.BatchItemId);
            var result = await native.MaterializeLotItemAsync(row, pin, c.Actor, decision.Reason, ct);
            if (result.Status >= 400) throw new Rejected(result.Status, result.Code!, [new(pin.BatchItemId, result.Code!)]);
            var (package, item) = ((Guid, Guid))result.Value!;
            m.ItemId = item;
            var point = pin.Source.Kind == "POINT_MEASUREMENT" ?
                new PointMeasuredSource(pin.Source.Kind, pin.Source.Id, pin.Source.Version!, pin.Source.ContentHash) : null;
            var context = await ContextCore(c.Actor, c.Project, package, item,
                new(pin.ContextId, point == null ? pin.Source.Id : Guid.Empty, point == null ? pin.Source.ContentHash : "",
                    pin.Plan.RoadPart!, pin.Plan.MethodCode!, false, decision.Reason, point), result.Version!, ct);
            selection.Add(new(item, context.Id, result.Version!));
        }
        await db.SaveChangesAsync(ct);
        var group = await CreateCore(c.Actor, c.Role, c.Project, new(snap.Proposal.Name, selection.ToArray()), ct, true);
        if (((NormalGroupFact)group.Value).Members.Length != snap.Members.Length) Reject(409, "lot_incomplete");
        return group.Id;
    }

    private async Task<LotProblem[]> CheckReady(NormalRepairLot row, NormalGroupFact group, CancellationToken ct)
    {
        var pins = Snapshot(row).Members;
        var reasons = new List<LotProblem>();
        var contexts = group.Members.Select(x => x.ContextId).ToArray();
        var actual = await db.Set<NormalGroupingContext>().AsNoTracking().Where(x => contexts.Contains(x.Id)).ToArrayAsync(ct);
        var ids = pins.Select(x => x.DefectId).ToArray();
        var defects = await db.Defects.AsNoTracking().Where(x => ids.Contains(x.Id) && x.ProjectId == row.ProjectId)
            .Select(x => new { x.Id, x.Status, Version = EF.Property<byte[]>(x, "RowVersion"), x.RoadSectionVersionId }).ToArrayAsync(ct);
        var taskIds = pins.Select(x => x.TaskId).ToArray();
        var tasks = await db.FieldInspectionTasks.AsNoTracking().Where(x => taskIds.Contains(x.Id) && x.ProjectId == row.ProjectId).ToArrayAsync(ct);
        var routes = await db.RoadSectionVersions.AsNoTracking().Where(x => x.IsCurrent).Where(x => db.FieldInspectionTasks.Any(t =>
            taskIds.Contains(t.Id) && t.RoadSectionVersionId == x.Id)).Select(x => x.Id).ToArrayAsync(ct);
        var confirmed = await db.FieldInspectionSubmissions.AsNoTracking().Where(x => taskIds.Contains(x.TaskId) && x.Readiness == "READY" &&
            db.FieldInspectionReviews.Any(r => r.SubmissionId == x.Id && r.TaskId == x.TaskId && r.Decision == "CONFIRM") &&
            !db.FieldInspectionSubmissions.Any(n => n.RootId == x.RootId && n.Revision > x.Revision))
            .Select(x => new { x.Id, x.TaskId, x.ContentHash }).ToArrayAsync(ct);
        var options = Options(row.ProjectId);
        foreach (var pin in pins)
        {
            var member = group.Members.SingleOrDefault(x => x.DefectId == pin.DefectId);
            var context = actual.SingleOrDefault(x => x.Id == member?.ContextId);
            if (member?.State != "ReadyToAssign" || member.TaskId != null || context == null ||
                context.SourceHash != pin.Source.ContentHash || (context.MeasuredSourceId ?? context.SourceSubmissionId) != pin.Source.Id ||
                context.RoadPart != pin.Plan.RoadPart || context.MethodCode != pin.Plan.MethodCode ||
                !options.Contains(pin.Option) || !routes.Contains(pin.Scope.RouteVersionId) ||
                !tasks.Any(x => x.Id == pin.TaskId && x.DefectId == pin.DefectId && Convert.ToBase64String(x.RowVersion) == pin.TaskVersion) ||
                !defects.Any(x => x.Id == pin.DefectId && x.Status == DefectStatus.Verified && x.RoadSectionVersionId == pin.Scope.RouteVersionId &&
                    Convert.ToBase64String(x.Version) == pin.DefectVersion) ||
                (pin.Source.Kind == "FIELD_SUBMISSION"
                    ? !confirmed.Any(x => x.Id == pin.Source.Id && x.TaskId == pin.TaskId && x.ContentHash == pin.Source.ContentHash)
                    : await AcceptedPointMeasurementSource.ReadAsync(db, row.ProjectId, pin.DefectId,
                        new(pin.Source.Kind, pin.Source.Id, pin.Source.Version!, pin.Source.ContentHash), ct) == null))
                reasons.Add(new(pin.BatchItemId, "APPROVED_SCOPE_CHANGED"));
        }
        return reasons.ToArray();
    }

    private async Task<Saved> DispatchLot(LotCommand c, NormalRepairLot row, LotDispatch input, CancellationToken ct)
    {
        if (row.State != "READY_TO_DISPATCH" || row.GroupId == null) Reject(409, "invalid_state_transition");
        if (input.CrewId == Guid.Empty || input.DueAt <= clock.GetUtcNow() ||
            string.IsNullOrWhiteSpace(input.Instructions) || input.Instructions.Length > 1000) Reject(400, "validation_error");
        var group = await View(c.Actor, c.Role, await Group(c.Project, row.GroupId.Value, ct), ct);
        var problems = await CheckReady(row, group, ct);
        if (problems.Length > 0) throw new Rejected(409, "lot_blocked", problems);
        var pins = Snapshot(row).Members;
        var taskIds = pins.Select(x => x.TaskId).ToArray();
        var tasks = await db.FieldInspectionTasks.AsNoTracking().Where(x => x.ProjectId == c.Project && taskIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var selections = group.Members.Select(m =>
        {
            var pin = pins.Single(x => x.DefectId == m.DefectId);
            var t = tasks[pin.TaskId];
            return new NormalGroupDispatchMemberInput(m.ItemId, m.ItemVersion, new(new(m.DefectId, pin.DefectVersion,
                t.SurveyId, t.SourceKind, t.RoadSectionVersionId, t.SegmentSetId, t.LayoutRevisionId, t.SlabId, "POST_REPAIR",
                t.RequiredMeasurementType, t.MeasurementScope, input.Instructions, input.CrewId, input.DueAt, t.MapPublicationId,
                t.CrsProfileRevisionId, t.FieldDiscoveryId), null, input.Instructions));
        }).ToArray();
        var saved = await DispatchCore(c.Actor, c.Role, c.Project, group.Id, new(input.CrewId, selections), group.Version, ct);
        row.Dispatch(saved.Id);
        foreach (var member in await LotMembers.Where(x => x.RevisionId == row.Id).ToArrayAsync(ct)) member.Reserved = false;
        return saved;
    }
}
