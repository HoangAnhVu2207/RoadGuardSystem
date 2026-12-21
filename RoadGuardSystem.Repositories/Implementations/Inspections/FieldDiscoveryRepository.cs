using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Inspections;

using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Integration;

using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository(RoadGuardDbContext db, IdempotencyOperationService receipts,
    RepairWorkflowRepository repairs, TimeProvider clock, Microsoft.Extensions.Configuration.IConfiguration? policyConfiguration = null) : IFieldDiscoveryRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] States = ["DRAFT", "PENDING_PM", "SUPPLEMENT_REQUIRED", "FAST_TRACK_READY",
        "KEEP_NEW", "LINK_EXISTING", "REJECT"];
    private DbSet<FieldDiscovery> Observations => db.Set<FieldDiscovery>();
    private DbSet<FieldDiscoveryGrant> Grants => db.Set<FieldDiscoveryGrant>();
    private DbSet<FieldDiscoveryEntry> Entries => db.Set<FieldDiscoveryEntry>();

    private sealed record Mutation(Guid Id, int Status, string Version, JsonElement Value, bool Replayed = false);
    private sealed class Denied(int status, string code, object? value = null) : Exception
    {
        public RepairWorkflowResult Result { get; } = new(status, code, Value: value);
    }

    private sealed class ExistingReceipt : Exception;
    [DoesNotReturn]
    private static void Deny(int status, string code) => throw new Denied(status, code);
    [DoesNotReturn]
    private static void Deny(int status, string code, object value) => throw new Denied(status, code, value);
    private static string Version(byte[] bytes) => Convert.ToBase64String(bytes);

    private static void RequireVersion(string expected, byte[] current)
    {
        if (expected.Trim('"') != Version(current)) Deny(409, "concurrency_conflict");
    }

    private static Mutation Outcome(Guid id, int status, string version, object value)
        => new(id, status, version, JsonSerializer.SerializeToElement(value, Json));

    private async Task<RepairWorkflowResult> WriteAsync(Guid actor, UserRoleCode role, UserRoleCode required,
        Guid project, string action, string key, object body, Func<CancellationToken, Task> guard,
        Func<CancellationToken, Task<Mutation>> write, CancellationToken token)
    {
        var operation = "field.observation." + action + ".v1";
        var fingerprint = RoadCoverageResolver.Hash(body);
        async Task Guard(CancellationToken ct)
        {
            if (role != required) Deny(403, "access_forbidden");
            await Anh02ReceiptAuthority.LockAsync(db, actor, project, ct);
            if (!await HasAuthorityAsync(db, actor, role, project, clock.GetUtcNow(), ct))
                Deny(403, "access_forbidden");
            await guard(ct);
        }

        while (true)
        {
            try
            {
                var result = await receipts.ExecuteSerializableAsync(actor, project, operation, key, fingerprint, async ct =>
                {
                    await Guard(ct);
                    if (await db.IdempotencyRecords.AsNoTracking().AnyAsync(row => row.ActorUserId == actor &&
                        row.ProjectId == project && row.Operation == operation && row.IdempotencyKey == key, ct))
                        throw new ExistingReceipt();
                    if (!await db.Projects.AnyAsync(row => row.Id == project && row.Status == ProjectStatus.Active, ct))
                        Deny(409, "project_not_active");
                    var effect = await write(ct);
                    return (effect.Id, JsonSerializer.Serialize(effect, Json));
                }, token, receiptAccessGuard: Guard);
                if (result.Status == IdempotencyOperationStatus.Conflict)
                    return new(409, "idempotency_key_reused");
                var effect = JsonSerializer.Deserialize<Mutation>(result.OutcomeJson, Json)!;
                return new(effect.Status, Value: effect.Value, Version: effect.Version,
                    Replayed: effect.Replayed || result.Status == IdempotencyOperationStatus.Replayed);
            }
            catch (ExistingReceipt) { db.ChangeTracker.Clear(); }
            catch (Denied denial) { db.ChangeTracker.Clear(); return denial.Result; }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new(409, "concurrency_conflict"); }
            catch (RepairFieldCoreRejectedException denial) { db.ChangeTracker.Clear(); return new(denial.Status, denial.Code); }
            catch (ArgumentException) { db.ChangeTracker.Clear(); return new(400, "validation_error"); }
        }
    }

    private static async Task<bool> HasAuthorityAsync(RoadGuardDbContext context, Guid actor, UserRoleCode role,
        Guid project, DateTimeOffset at, CancellationToken token)
    {
        var today = DateOnly.FromDateTime(at.UtcDateTime);
        return await new AnhHuyFactsRepository(context).IsCurrentActorAsync(actor, role, token) &&
            await context.ProjectMembers.AsNoTracking().AnyAsync(row => row.ProjectId == project && row.UserId == actor &&
                row.RoleCode == role && row.Status == ProjectMemberStatus.Active && row.ValidFrom <= today &&
                (row.ValidTo == null || row.ValidTo >= today), token);
    }

    private static Task<FieldInspectionTask?> ParentAsync(RoadGuardDbContext context, Guid project, Guid task,
        CancellationToken token)
        => context.FieldInspectionTasks.FromSqlInterpolated(
            $"SELECT * FROM [FieldInspectionTasks] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={task}")
            .AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == project, token);

    private static Task<FieldInspectionAssignment?> ActiveAssignmentAsync(RoadGuardDbContext context, Guid task,
        CancellationToken token)
        => context.FieldInspectionAssignments.FromSqlInterpolated(
            $"SELECT * FROM [FieldInspectionAssignments] WITH (UPDLOCK,HOLDLOCK) WHERE [FieldInspectionTaskId]={task}")
            .AsNoTracking().SingleOrDefaultAsync(row => row.Status == FieldInspectionAssignmentStatus.Active, token);

    private static bool CanReport(FieldInspectionTaskStatus status)
        => status is FieldInspectionTaskStatus.InProgress or FieldInspectionTaskStatus.SupplementRequired;

    private async Task<(FieldInspectionTask Task, FieldInspectionAssignment Assignment)> CrewParentAsync(
        Guid actor, Guid project, Guid task, Guid? assignment, CancellationToken token)
    {
        var parent = await ParentAsync(db, project, task, token);
        if (parent is null) Deny(404, "not_found");
        var active = await ActiveAssignmentAsync(db, task, token);
        if (active is null || active.AssignedToUserId != actor || assignment is Guid id && active.Id != id)
            Deny(403, "access_forbidden");
        return (parent, active);
    }

    private Task<FieldDiscovery?> FindAsync(Guid project, Guid observation, bool locked, CancellationToken token)
        => (locked
            ? Observations.FromSqlInterpolated($"SELECT * FROM [FieldDiscoveries] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={observation}")
            : Observations.AsNoTracking()).SingleOrDefaultAsync(row => row.ProjectId == project && row.Id == observation, token);

    private async Task GuardObservationAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        CancellationToken token)
    {
        var row = await FindAsync(project, observation, true, token);
        if (row is null) Deny(404, "not_found");
        if (role == UserRoleCode.RepairCrew)
        {
            if (row.CrewId != actor) Deny(404, "not_found");
            await CrewParentAsync(actor, project, row.ParentTaskId, row.ParentAssignmentId, token);
        }
        else if (row.State == "DRAFT") Deny(404, "not_found");
    }

    private async Task<Mutation?> OriginAsync(Guid project, Guid origin, string hash, CancellationToken token)
    {
        if (origin == Guid.Empty) Deny(400, "validation_error");
        var existing = await Entries.FromSqlInterpolated(
            $"SELECT * FROM [FieldDiscoveryEntries] WITH (UPDLOCK,HOLDLOCK) WHERE [ProjectId]={project} AND [OriginId]={origin}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (existing is null) return null;
        if (existing.ContentHash != hash) Deny(409, "origin_content_conflict");
        var effect = JsonSerializer.Deserialize<Mutation>(existing.OutcomeJson!, Json)!;
        return effect with { Replayed = true };
    }

    public Task<RepairWorkflowResult> CreateDraftAsync(Guid actor, UserRoleCode role, Guid project, Guid parentTask,
        FieldDiscoveryDraftInput input, string key, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.RepairCrew, project, "draft", key, new { parentTask, input },
            async ct => { await CrewParentAsync(actor, project, parentTask, null, ct); },
            async ct =>
            {
                if (input.ClientObservationId == Guid.Empty) Deny(400, "validation_error");
                var (task, assignment) = await CrewParentAsync(actor, project, parentTask, null, ct);
                var row = await Observations.SingleOrDefaultAsync(x => x.ProjectId == project && x.CrewId == actor &&
                    x.ClientObservationId == input.ClientObservationId, ct);
                if (row is not null && (row.ParentTaskId != parentTask || row.ParentAssignmentId != assignment.Id))
                    Deny(409, "origin_content_conflict");
                var replayed = row is not null;
                if (row is null)
                {
                    if (!CanReport(task.Status)) Deny(409, "invalid_state_transition");
                    row = new FieldDiscovery(Guid.NewGuid(), project, parentTask, assignment.Id, actor,
                        input.ClientObservationId, clock.GetUtcNow());
                    Observations.Add(row);
                    await db.SaveChangesAsync(ct);
                }
                var view = await ViewAsync(row, ct);
                return Outcome(row.Id, 201, view.Version, view) with { Replayed = replayed };
            }, token);

    public Task<RepairWorkflowResult> CreateGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid parentTask,
        FieldDiscoveryGrantInput input, string key, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.ProjectManager, project, "grant", key, new { parentTask, input },
            async ct => { if (await ParentAsync(db, project, parentTask, ct) is null) Deny(404, "not_found"); },
            async ct =>
            {
                if (input.AssignmentId == Guid.Empty || input.PolicyRevisionId == Guid.Empty || input.SegmentId == Guid.Empty ||
                    input.Scope is null || !HasText(input.RepairPlan, 1000) || input.EndsAt <= input.StartsAt)
                    Deny(400, "validation_error");
                var task = (await ParentAsync(db, project, parentTask, ct))!;
                var assignment = await ActiveAssignmentAsync(db, parentTask, ct);
                var now = clock.GetUtcNow();
                if (assignment is null || assignment.Id != input.AssignmentId ||
                    task.Status is not (FieldInspectionTaskStatus.NewAssigned or FieldInspectionTaskStatus.Accepted or
                        FieldInspectionTaskStatus.InProgress or FieldInspectionTaskStatus.SupplementRequired) ||
                    !await HasAuthorityAsync(db, assignment.AssignedToUserId, UserRoleCode.RepairCrew, project, now, ct))
                    Deny(409, "field_parent_assignment_unavailable");
                if (input.EndsAt <= now || input.StartsAt < assignment.AssignedAt || input.EndsAt > task.DueAt)
                    Deny(409, "field_grant_time_conflict");
                var policy = await PolicyAsync(project, input.PolicyRevisionId, ct);
                if (policy is null || policy.IsRevoked || policy.PublishedAt > now || RepairWorkflowRepository.DiscoveryMeasurementType(policy) is null ||
                    !await db.DefectTypes.AnyAsync(x => x.Code == policy.DefectTypeCode && x.IsActive, ct))
                    Deny(409, "policy_unavailable");
                if (await PinnedScopeAsync(project, task, input.SegmentId, input.Scope, ct) is null)
                    Deny(409, "field_grant_scope_mismatch");
                var row = new FieldDiscoveryGrant(Guid.NewGuid(), project, parentTask, assignment.Id,
                    assignment.AssignedToUserId, actor, policy.Id, policy.DefectTypeCode, JsonSerializer.Serialize(input.Scope, Json),
                    input.SegmentId, input.RepairPlan.Trim(), input.StartsAt.ToUniversalTime(), input.EndsAt.ToUniversalTime(), now);
                Grants.Add(row);
                Audit(actor, now, "field_observation_grant_issued", "FieldDiscoveryGrant", row.Id, row.RepairPlan, input);
                await db.SaveChangesAsync(ct);
                return Outcome(row.Id, 201, Version(row.RowVersion), GrantView(row, policy));
            }, token);

    public Task<RepairWorkflowResult> RevokeGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid parentTask,
        Guid grant, FieldDiscoveryRevokeInput input, string key, string version, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.ProjectManager, project, "revoke", key,
            new { parentTask, grant, input, version },
            async ct => { if (await FindGrantAsync(project, parentTask, grant, ct) is null) Deny(404, "not_found"); },
            async ct =>
            {
                if (!HasText(input.Reason, 1000)) Deny(400, "validation_error");
                var row = (await FindGrantAsync(project, parentTask, grant, ct))!;
                RequireVersion(version, row.RowVersion);
                if (row.RevokedAt is not null) Deny(409, "invalid_state_transition");
                var now = clock.GetUtcNow();
                row.Revoke(actor, now, input.Reason.Trim());
                Audit(actor, now, "field_observation_grant_revoked", "FieldDiscoveryGrant", row.Id, row.RevocationReason!, input);
                await db.SaveChangesAsync(ct);
                var policy = (await PolicyAsync(project, row.PolicyRevisionId, ct))!;
                return Outcome(row.Id, 200, Version(row.RowVersion), GrantView(row, policy));
            }, token);

    public async Task<RepairWorkflowResult> ListGrantsAsync(Guid actor, UserRoleCode role, Guid project, Guid parentTask,
        CancellationToken token)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew) ||
            !await HasAuthorityAsync(db, actor, role, project, clock.GetUtcNow(), token))
            return new(403, "access_forbidden");
        if (!await db.FieldInspectionTasks.AnyAsync(x => x.Id == parentTask && x.ProjectId == project, token))
            return new(404, "not_found");
        var rows = Grants.AsNoTracking().Where(x => x.ProjectId == project && x.ParentTaskId == parentTask);
        if (role == UserRoleCode.RepairCrew)
            rows = rows.Where(x => x.CrewId == actor && db.FieldInspectionAssignments.Any(a => a.Id == x.ParentAssignmentId &&
                a.AssignedToUserId == actor && a.Status == FieldInspectionAssignmentStatus.Active));
        var grants = await rows.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).ToArrayAsync(token);
        var policyIds = grants.Select(x => x.PolicyRevisionId).Distinct().ToArray();
        var policies = await db.Set<RepairPolicyRevision>().AsNoTracking().Include(x => x.Measurements)
            .Where(x => x.ProjectId == project && policyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, token);
        return new(200, Value: grants.Select(x => GrantView(x, policies[x.PolicyRevisionId])).ToArray());
    }

    private Task<FieldDiscoveryGrant?> FindGrantAsync(Guid project, Guid task, Guid grant, CancellationToken token)
        => Grants.FromSqlInterpolated($"SELECT * FROM [FieldDiscoveryGrants] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={grant}")
            .SingleOrDefaultAsync(x => x.ProjectId == project && x.ParentTaskId == task, token);

    private Task<RepairPolicyRevision?> PolicyAsync(Guid project, Guid policy, CancellationToken token)
        => db.Set<RepairPolicyRevision>().AsNoTracking().Include(x => x.Measurements).Include(x => x.Revocations)
            .SingleOrDefaultAsync(x => x.ProjectId == project && x.Id == policy, token);

    private static FieldDiscoveryGrantView GrantView(FieldDiscoveryGrant row, RepairPolicyRevision policy)
        => new(row.Id, row.ParentAssignmentId, row.CrewId, row.PolicyRevisionId, row.DefectTypeCode, row.SegmentId,
            JsonSerializer.Deserialize<RepairActualScopeData>(row.ScopeJson, Json)!, row.RepairPlan,
            row.StartsAt, row.EndsAt, row.RevokedAt, Version(row.RowVersion),
            policy.ChecklistVersion, policy.Measurements.ToArray(), policy.StopConditions.ToArray());

    private static bool HasText(string? value, int limit) => !string.IsNullOrWhiteSpace(value) && value.Length <= limit;

    private void Audit(Guid actor, DateTimeOffset at, string action, string entity, Guid id, string reason, object source)
        => db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), actor, at, action, entity, id, null,
            JsonSerializer.Serialize(source, Json), reason, "field.observation", id, ["source"]));
}
