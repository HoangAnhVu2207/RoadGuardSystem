using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository : IFieldPolicyPointRepository
{
    private bool PolicyPointsEnabled => policyConfiguration?.GetValue<bool>(FieldPolicyAssignmentAdmission.FeatureKey) == true;
    private DbSet<FieldPolicySetRevision> PolicySets => db.Set<FieldPolicySetRevision>();
    private DbSet<FieldPolicyPointExecution> PolicyPoints => db.Set<FieldPolicyPointExecution>();
    private DbSet<FieldPolicyPointEntry> PolicyEntries => db.Set<FieldPolicyPointEntry>();
    private DbSet<FieldPolicyNormalReferral> PolicyReferrals => db.Set<FieldPolicyNormalReferral>();
    private static FieldPolicySetView SetView(FieldPolicySetRevision value) => new(value.Id, value.ProjectId,
        value.Name, value.PublishedBy, value.PublishedAt, value.EffectiveFrom, value.EffectiveTo, value.RevokedAt,
        value.Rules().ToArray(), Version(value.RowVersion));

    public Task<bool> IsPolicyPointAsync(Guid project, Guid point, CancellationToken token)
        => PolicyPoints.AsNoTracking().AnyAsync(x => x.Id == point && x.ProjectId == project, token);

    public Task<RepairWorkflowResult> PublishPolicySetAsync(Guid actor, UserRoleCode role, Guid project,
        FieldPolicySetPublishInput input, string key, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.ProjectManager, project, "policy.set.publish", key, input,
            _ => Task.CompletedTask, async ct =>
            {
                if (!PolicyPointsEnabled) Deny(404, "feature_disabled");
                if (input.OriginId == Guid.Empty || input.Rules is null || input.Rules.Any(x => x is null))
                    Deny(400, "validation_error");
                if (await PolicySets.AnyAsync(x => x.Id == input.OriginId, ct)) Deny(409, "origin_content_conflict");
                var now = clock.GetUtcNow();
                var rules = input.Rules;
                var ids = rules.Select(x => x.PolicyRevisionId).Distinct().ToArray();
                var policies = await db.Set<RepairPolicyRevision>().Where(x => ids.Contains(x.Id) &&
                    x.ProjectId == project && x.PublishedAt <= now).Include(x => x.Measurements)
                    .Include(x => x.Revocations).ToArrayAsync(ct);
                if (policies.Length != ids.Length || policies.Any(x => x.IsRevoked ||
                    x.Measurements.Count == 0)) Deny(409, "policy_unavailable");
                foreach (var rule in rules)
                {
                    var segment = await db.RoadSegments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == rule.SegmentId &&
                        x.RoadSectionVersionId == rule.RouteVersionId, ct);
                    if (segment?.FromOffsetMeters is not double from || segment.ToOffsetMeters is not double to ||
                        (double)rule.FromMeters < from || (double)rule.ToMeters > to ||
                        !await db.RoadSectionVersions.AnyAsync(x => x.Id == rule.RouteVersionId && x.IsCurrent &&
                            db.RoadSections.Any(r => r.Id == x.RoadSectionId && r.ProjectId == project), ct))
                        Deny(409, "policy_application_scope_invalid");
                }
                for (var i = 0; i < rules.Length; i++)
                    for (var j = i + 1; j < rules.Length; j++)
                    {
                        var a = rules[i]; var b = rules[j];
                        if (a.RouteVersionId == b.RouteVersionId && a.SegmentId == b.SegmentId &&
                            policies.Single(x => x.Id == a.PolicyRevisionId).DefectTypeCode ==
                            policies.Single(x => x.Id == b.PolicyRevisionId).DefectTypeCode &&
                            a.FromMeters < b.ToMeters && b.FromMeters < a.ToMeters &&
                            a.OffsetFromMeters < b.OffsetToMeters && b.OffsetFromMeters < a.OffsetToMeters)
                            Deny(409, "policy_application_ambiguous");
                    }
                var row = FieldPolicySetRevision.Publish(input.OriginId, project, actor, input.Name, rules,
                    input.EffectiveFrom, input.EffectiveTo, now);
                PolicySets.Add(row);
                Audit(actor, now, "field_policy_set_published", "FieldPolicySetRevision", row.Id,
                    "Published project/type/scope policy selection", new { row.Id });
                await db.SaveChangesAsync(ct);
                return Outcome(row.Id, 201, Version(row.RowVersion), SetView(row));
            }, token);

    public async Task<RepairWorkflowResult> ListPolicySetsAsync(Guid actor, UserRoleCode role, Guid project,
        string? state, string? search, Guid? afterId, int limit, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) ||
            !await HasAuthorityAsync(db, actor, role, project, now, token)) return new(403, "access_forbidden");
        if (!PolicyPointsEnabled) return new(404, "feature_disabled");
        var query = PolicySets.AsNoTracking().Where(x => x.ProjectId == project && x.PublishedAt <= now);
        if (!string.IsNullOrEmpty(search)) query = query.Where(x => x.Name.Contains(search));
        if (afterId is Guid after) query = query.Where(x => x.Id.CompareTo(after) > 0);
        query = state switch
        {
            "ACTIVE" => query.Where(x => x.RevokedAt == null && x.EffectiveFrom <= now && now < x.EffectiveTo),
            "SCHEDULED" => query.Where(x => x.RevokedAt == null && x.EffectiveFrom > now),
            "EXPIRED" => query.Where(x => x.RevokedAt == null && x.EffectiveTo <= now),
            "REVOKED" => query.Where(x => x.RevokedAt != null),
            _ => query
        };
        var rows = await query.OrderBy(x => x.Id).Take(limit + 1).ToArrayAsync(token);
        return new(200, Value: new FieldPolicySetPage(rows.Take(limit).Select(SetView).ToArray(),
            rows.Length > limit ? rows[limit - 1].Id : null, limit, now));
    }

    public async Task<RepairWorkflowResult> ReadPolicySetAsync(Guid actor, UserRoleCode role, Guid project, Guid id, CancellationToken token)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor or UserRoleCode.RepairCrew) ||
            !await HasAuthorityAsync(db, actor, role, project, clock.GetUtcNow(), token)) return new(403, "access_forbidden");
        var row = await PolicySets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ProjectId == project, token);
        if (row is null) return new(404, "not_found");
        if (role == UserRoleCode.RepairCrew && !await db.Set<FieldPolicyTaskIntent>().AnyAsync(x =>
            x.PolicySetId == id && x.ProjectId == project && db.FieldInspectionAssignments.Any(a =>
                a.FieldInspectionTaskId == x.TaskId && a.AssignedToUserId == actor && a.EndedAt == null &&
                a.Status == FieldInspectionAssignmentStatus.Active), token) &&
            !await PolicyPoints.AnyAsync(x => x.PolicySetId == id && x.ProjectId == project && x.CrewId == actor &&
                db.FieldInspectionAssignments.Any(a => a.Id == x.AssignmentId && a.AssignedToUserId == actor &&
                    a.EndedAt == null && a.Status == FieldInspectionAssignmentStatus.Active), token))
            return new(403, "access_forbidden");
        return new(200, Value: SetView(row), Version: Version(row.RowVersion));
    }

    public Task<RepairWorkflowResult> RevokePolicySetAsync(Guid actor, UserRoleCode role, Guid project, Guid id,
        string reason, string key, string version, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.ProjectManager, project, "policy.set.revoke", key, new { id, reason, version },
            async ct => { if (!await PolicySets.AnyAsync(x => x.Id == id && x.ProjectId == project, ct)) Deny(404, "not_found"); },
            async ct =>
            {
                var row = await PolicySets.SingleAsync(x => x.Id == id && x.ProjectId == project, ct);
                RequireVersion(version, row.RowVersion);
                if (row.RevokedAt is not null) Deny(409, "policy_set_revoked");
                row.Revoke(actor, reason, clock.GetUtcNow());
                Audit(actor, clock.GetUtcNow(), "field_policy_set_revoked", "FieldPolicySetRevision", id, reason, new { id });
                await db.SaveChangesAsync(ct);
                return Outcome(id, 201, Version(row.RowVersion), SetView(row));
            }, token);
}
