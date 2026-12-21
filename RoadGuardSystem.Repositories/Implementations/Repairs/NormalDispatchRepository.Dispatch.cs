using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class NormalDispatchRepository
{
    public Task<RepairWorkflowResult> DispatchAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId,
        NormalGroupDispatchInput input, string key, string version, CancellationToken token)
        => Write(actor, role, UserRoleCode.ProjectManager, project, "dispatch", key, new { groupId, input, version },
            async ct => { await Group(project, groupId, ct); }, async ct =>
            {
                if (await Lots.AnyAsync(x => x.GroupId == groupId, ct)) Reject(409, "normal_lot_dispatch_required");
                return await DispatchCore(actor, role, project, groupId, input, version, ct);
            }, token);

    private async Task<Saved> DispatchCore(Guid actor, UserRoleCode role, Guid project, Guid groupId, NormalGroupDispatchInput input, string version, CancellationToken ct)
    {
                var row = await Group(project, groupId, ct);
                var view = await View(actor, role, row, ct);
                if (view.Version != version) Reject(409, "concurrency_conflict");
                if (row.State != "PLANNED") Reject(409, "invalid_state_transition");
                if (input.CrewId == Guid.Empty || input.Members is null || input.Members.Length != view.Members.Length ||
                    input.Members.Any(x => x is null) ||
                    input.Members.Select(x => x.ItemId).Distinct().Count() != input.Members.Length ||
                    input.Members.Any(x => x.Assignment?.Task is null || x.Assignment.Task.AssignedToUserId != input.CrewId ||
                        x.Assignment.PolicyRevisionId != null)) Reject(400, "validation_error");
                if (await db.Set<NormalGroupDispatchIntent>().AnyAsync(x => x.GroupId == groupId, ct))
                    Reject(409, "normal_group_dispatch_already_created");
                foreach (var selection in input.Members.OrderBy(x => x.ItemId))
                {
                    var member = view.Members.SingleOrDefault(x => x.ItemId == selection.ItemId);
                    if (member is null || member.ItemVersion != selection.ItemVersion) Reject(409, "concurrency_conflict");
                    var item = await Item(project, member.PackageId, member.ItemId, ct);
                    if (ItemVersion(item) != selection.ItemVersion || item.State != RepairItemState.ReadyToAssign || item.Mode != RepairMode.Normal)
                        Reject(409, "normal_group_member_changed");
                }
                var intent = new NormalGroupDispatchIntent(Guid.NewGuid(), groupId, project, actor, input.CrewId,
                    clock.GetUtcNow(), JsonSerializer.Serialize(input, Json));
                db.Add(intent);
                var steps = input.Members.Select(x => NormalGroupDispatchStep.Pending(intent.Id, x.ItemId)).ToArray();
                db.AddRange(steps);
                await db.SaveChangesAsync(ct);
                foreach (var selection in input.Members.OrderBy(x => x.ItemId))
                {
                    var member = view.Members.Single(x => x.ItemId == selection.ItemId);
                    var effect = await assignments.AssignInTransactionAsync(new(actor, role, project, member.PackageId,
                        member.ItemId, selection.Assignment, $"ng-{intent.Id:N}-{member.ItemId:N}", selection.ItemVersion), ct);
                    if (effect.Status >= 400) Reject(effect.Status, effect.Code ?? "normal_group_assignment_denied");
                    steps.Single(x => x.ItemId == member.ItemId).Observe(true, null, clock.GetUtcNow());
                }
                Audit(actor, "normal_group_dispatched", groupId, new { intent.Id, intent.CrewId, input.Members }, "Atomic native NORMAL assignments");
                return new Saved(intent.Id, 201, new NormalGroupDispatchReceipt(intent.Id, groupId, "COMMITTED"), null);
    }

    private async Task<NormalGroupDispatchIntent> Intent(Guid project, Guid groupId, Guid intent, CancellationToken token)
    {
        await Group(project, groupId, token);
        var row = await db.Set<NormalGroupDispatchIntent>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == intent && x.GroupId == groupId && x.ProjectId == project, token);
        if (row is null) Reject(404, "not_found");
        return row;
    }

    public Task<RepairWorkflowResult> DispatchProgressAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, Guid intent,
        CancellationToken token)
        => role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor)
            ? Task.FromResult(new RepairWorkflowResult(403, "access_forbidden")) : Read(actor, role, project, async ct =>
            {
                var saved = await Intent(project, groupId, intent, ct);
                var steps = await db.Set<NormalGroupDispatchStep>().AsNoTracking().Where(x => x.IntentId == intent).OrderBy(x => x.ItemId).ToArrayAsync(ct);
                var request = JsonSerializer.Deserialize<NormalGroupDispatchInput>(saved.RequestJson, Json)!;
                if (steps.Length == 0 || !steps.Select(x => x.ItemId).ToHashSet().SetEquals(request.Members.Select(x => x.ItemId)) ||
                    steps.Any(x => x.State != "COMMITTED")) Reject(409, "normal_group_dispatch_incomplete");
                var itemIds = steps.Select(x => x.ItemId).ToArray();
                var evidence = await (from entry in db.Set<RepairItemLifecycleEvent>().AsNoTracking()
                                      join binding in db.Set<RepairFieldTaskBinding>().AsNoTracking() on entry.BindingId equals (Guid?)binding.Id
                                      where entry.ProjectId == project && entry.Kind == "ASSIGNED" && entry.Mode == RepairMode.Normal &&
                                          entry.ActorId == saved.RequestedBy && itemIds.Contains(entry.ItemId) &&
                                          binding.ProjectId == project && binding.ItemId == entry.ItemId && binding.Mode == RepairMode.Normal &&
                                          binding.AssignedBy == saved.RequestedBy && binding.CrewId == saved.CrewId
                                      select new { entry.ItemId, entry.SourceVersion, Binding = binding }).ToArrayAsync(ct);
                var facts = new List<NormalGroupDispatchStepFact>();
                foreach (var step in steps)
                {
                    var expected = request.Members.Single(x => x.ItemId == step.ItemId);
                    var matches = evidence.Where(x => x.ItemId == step.ItemId && x.SourceVersion == expected.ItemVersion).ToArray();
                    if (matches.Length != 1) Reject(409, "normal_group_dispatch_effect_unverified");
                    var actual = matches[0];
                    facts.Add(new(step.ItemId, step.State, step.Code, step.ObservedAt, actual.Binding.Id,
                        actual.Binding.TaskId, actual.Binding.AssignmentId, actual.SourceVersion));
                }
                return new(200, Value: new NormalGroupDispatchProgress(intent, groupId, "COMMITTED", facts.ToArray()));
            }, token);

}
