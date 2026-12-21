using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class NormalDispatchRepository
{
    public Task<RepairWorkflowResult> ListAsync(Guid actor, UserRoleCode role, Guid project, Guid? afterGroupId, int limit, CancellationToken token)
        => Read(actor, role, project, async ct =>
        {
            if (limit is < 1 or > 50 || afterGroupId == Guid.Empty) Reject(400, "validation_error");
            var query = db.Set<NormalDispatchGroup>().AsNoTracking().Where(x => x.ProjectId == project &&
                (role != UserRoleCode.RepairCrew || db.Set<NormalDispatchGroupMember>().Any(m => m.GroupId == x.Id &&
                    db.RepairItems.Any(i => i.Id == m.ItemId && i.ProjectId == project && i.CrewId == actor &&
                        !db.Set<RoadGuardSystem.BusinessObjects.Projects.ObligationResponsibility>().Any(o => o.ObligationId == i.ObligationId && o.CurrentProjectId != project)))));
            if (afterGroupId is Guid after)
            {
                if (!await query.AnyAsync(x => x.Id == after, ct)) Reject(400, "validation_error");
                query = query.Where(x => x.Id.CompareTo(after) > 0);
            }
            var page = await query.OrderBy(x => x.Id).Take(limit + 1).ToArrayAsync(ct);
            var views = new List<NormalGroupFact>();
            foreach (var row in page.Take(limit)) views.Add(await View(actor, role, row, ct));
            return new(200, Value: new NormalGroupPageFact(views.ToArray(), page.Length > limit ? views[^1].Id : null, limit));
        }, token);

    private async Task<NormalDispatchGroup> Group(Guid project, Guid groupId, CancellationToken token)
    {
        var row = await db.Set<NormalDispatchGroup>().FromSqlInterpolated(
            $"SELECT * FROM [NormalDispatchGroups] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={groupId}")
            .SingleOrDefaultAsync(x => x.ProjectId == project, token);
        if (row is null) Reject(404, "not_found");
        return row;
    }

    private async Task<NormalGroupFact> View(Guid actor, UserRoleCode role, NormalDispatchGroup groupId, CancellationToken token)
    {
        var members = await (from member in db.Set<NormalDispatchGroupMember>().AsNoTracking()
                             join item in db.RepairItems.AsNoTracking() on member.ItemId equals item.Id
                             join obligation in db.RepairObligations.AsNoTracking() on item.ObligationId equals obligation.Id
                             join binding in db.Set<RepairFieldTaskBinding>().AsNoTracking() on item.CurrentBindingId equals (Guid?)binding.Id into bindings
                             from binding in bindings.DefaultIfEmpty()
                             join owner in db.Set<RoadGuardSystem.BusinessObjects.Projects.ObligationResponsibility>().AsNoTracking()
                                 on item.ObligationId equals owner.ObligationId into owners
                             from owner in owners.DefaultIfEmpty()
                             where member.GroupId == groupId.Id && member.ProjectId == groupId.ProjectId
                             orderby member.ItemId
                             select new NormalGroupMemberFact(item.Id, member.PackageId, item.DefectId, member.ContextId,
                                 owner != null && owner.CurrentProjectId != groupId.ProjectId ? "RESPONSIBILITY_CHANGED" : item.State.ToString(),
                                 owner != null && owner.CurrentProjectId != groupId.ProjectId ? null : item.CrewId,
                                 binding == null || owner != null && owner.CurrentProjectId != groupId.ProjectId ? null : binding.TaskId,
                                 binding == null || owner != null && owner.CurrentProjectId != groupId.ProjectId ? null : binding.AssignmentId,
                                 owner != null && owner.CurrentProjectId != groupId.ProjectId ? "" : Convert.ToBase64String(EF.Property<byte[]>(item, "RowVersion")),
                                 (owner == null || owner.CurrentProjectId == groupId.ProjectId) && item.State == RepairItemState.Confirmed && item.EffectiveDecisionId != null &&
                                 obligation.EffectiveResolutionDecisionId == item.EffectiveDecisionId)).ToArrayAsync(token);
        // A Crew receives only their actual work; do not expose other crews' IDs/counts through coordination.
        var visible = role == UserRoleCode.RepairCrew ? members.Where(x => x.CrewId == actor).ToArray() : members;
        if (role == UserRoleCode.RepairCrew && visible.Length == 0) Reject(404, "not_found");
        var visibility = role == UserRoleCode.RepairCrew ? "ASSIGNED_MEMBERS_ONLY" : "FULL";
        var version = RoadCoverageResolver.Hash(new
        {
            groupId.Id,
            groupId.State,
            rowVersion = Convert.ToBase64String(groupId.RowVersion),
            visibility,
            members = visible
        });
        var state = groupId.State == "COMPLETED" && members.Any(x => !x.Confirmed) ? "COMPLETION_INVALIDATED" : groupId.State;
        return new(groupId.Id, groupId.ProjectId, groupId.Name, state, visibility, visible, visible.Count(x => x.Confirmed), version, groupId.State);
    }

    public Task<RepairWorkflowResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, CancellationToken token)
        => Read(actor, role, project, async ct =>
        {
            var view = await View(actor, role, await Group(project, groupId, ct), ct);
            return new(200, Value: view, Version: view.Version);
        }, token);

    public Task<RepairWorkflowResult> CreateAsync(Guid actor, UserRoleCode role, Guid project, NormalGroupCreateInput input,
        string key, CancellationToken token)
        => Write(actor, role, UserRoleCode.ProjectManager, project, "create", key, input, _ => Task.CompletedTask, async ct =>
            {
                return await CreateCore(actor, role, project, input, ct);
            }, token);

    private async Task<Saved> CreateCore(Guid actor, UserRoleCode role, Guid project, NormalGroupCreateInput input, CancellationToken ct, bool fromLot = false)
    {
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 200 || input.Members is null ||
                input.Members.Length is < 2 or > 100 || input.Members.Any(x => x is null) ||
                input.Members.Select(x => x.ItemId).Distinct().Count() != input.Members.Length)
                Reject(400, "validation_error");
            // Stable item order serializes competing selections before checking filtered unique reservations.
            foreach (var selection in input.Members.OrderBy(x => x.ItemId))
            {
                if (!fromLot && await IsLotItem(selection.ItemId, ct)) Reject(409, "normal_lot_reserved");
                var context = await db.Set<NormalGroupingContext>().AsNoTracking().SingleOrDefaultAsync(x =>
                    x.Id == selection.ContextId && x.ItemId == selection.ItemId && x.ProjectId == project, ct);
                if (context is null) Reject(409, "normal_group_context_changed");
                var item = await Item(project, context.PackageId, selection.ItemId, ct);
                if (ItemVersion(item) != selection.ItemVersion) Reject(409, "concurrency_conflict");
            }
            var candidates = await Candidates(project, ct);
            var selected = new List<NormalGroupCandidateFact>();
            foreach (var selection in input.Members)
            {
                var fact = candidates.SingleOrDefault(x => x.ItemId == selection.ItemId);
                if (fact?.Context?.Id != selection.ContextId || fact.ItemVersion != selection.ItemVersion)
                    Reject(409, "normal_group_context_changed");
                selected.Add(fact);
            }
            if (selected.Select(x => x.Grouping.DefectId).Distinct().Count() != selected.Count)
                Reject(409, "normal_group_duplicate_defect_scope");
            var suggestion = RepairGrouping.Suggest(selected.Select(x => x.Grouping));
            if (suggestion.Exclusions.Count != 0 || suggestion.Suggestions.Count != 1 ||
                suggestion.Suggestions[0].Members.Count != selected.Count) Reject(409, "normal_group_incompatible_members");
            var groupId = NormalDispatchGroup.Create(Guid.NewGuid(), project, input.Name.Trim(), actor, clock.GetUtcNow());
            db.Add(groupId);
            db.AddRange(selected.Select(x => NormalDispatchGroupMember.Capture(groupId, x.Context!)));
            Audit(actor, "normal_group_created", groupId.Id, new { groupId.Id, input.Members }, "Selected NORMAL coordination scope");
            await db.SaveChangesAsync(ct);
            var view = await View(actor, role, groupId, ct);
            return new Saved(groupId.Id, 201, view, view.Version);
    }

    public Task<RepairWorkflowResult> CloseAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId,
        NormalGroupCloseInput input, string key, string version, CancellationToken token)
        => Write(actor, role, UserRoleCode.ProjectManager, project, "close", key, new { groupId, input, version },
            async ct => { await Group(project, groupId, ct); }, async ct =>
            {
                var row = await Group(project, groupId, ct);
                var view = await View(actor, role, row, ct);
                if (view.Version != version) Reject(409, "concurrency_conflict");
                if (row.State != "PLANNED") Reject(409, "invalid_state_transition");
                if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 1000) Reject(400, "validation_error");
                if (await (from intent in db.Set<NormalGroupDispatchIntent>()
                           join step in db.Set<NormalGroupDispatchStep>() on intent.Id equals step.IntentId
                           where intent.GroupId == groupId && step.State != "COMMITTED"
                           select step).AnyAsync(ct)) Reject(409, "normal_group_dispatch_pending");
                if (input.Completed && view.ConfirmedCount != view.Members.Length)
                    Reject(409, "normal_group_members_not_confirmed");
                row.Close(input.Completed, input.Reason, clock.GetUtcNow());
                // The member history trigger must observe the persisted closed parent before releasing reservations.
                await db.SaveChangesAsync(ct);
                foreach (var member in await db.Set<NormalDispatchGroupMember>().Where(x => x.GroupId == groupId).ToArrayAsync(ct)) member.Release();
                Audit(actor, "normal_group_closed", groupId, new { input.Completed, memberIds = view.Members.Select(x => x.ItemId) }, input.Reason);
                await db.SaveChangesAsync(ct);
                var closed = await View(actor, role, row, ct);
                return new Saved(groupId, 200, closed, closed.Version);
            }, token);
}
