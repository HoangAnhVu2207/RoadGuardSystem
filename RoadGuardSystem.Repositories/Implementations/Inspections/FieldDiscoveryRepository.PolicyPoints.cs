using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Repositories.Implementations.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private async Task<FieldPolicyPointExecution> PolicyPointAsync(Guid project, Guid point, CancellationToken token)
    {
        var row = await PolicyPoints.FromSqlInterpolated(
            $"SELECT * FROM [FieldPolicyPointExecutions] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={point}")
            .SingleOrDefaultAsync(x => x.ProjectId == project, token);
        if (row is null) Deny(404, "not_found");
        return row;
    }
    private async Task PolicyPointGuardAsync(Guid actor, UserRoleCode role, Guid project, Guid point, CancellationToken token)
    {
        var row = await PolicyPoints.AsNoTracking().SingleOrDefaultAsync(x => x.Id == point && x.ProjectId == project, token);
        if (row is null) Deny(404, "not_found");
        if (role == UserRoleCode.RepairCrew)
        {
            if (row.CrewId != actor) Deny(404, "not_found");
            await CrewParentAsync(actor, project, row.ParentTaskId, row.AssignmentId, token);
        }
    }
    private async Task<FieldPolicySubjectVersion> PolicySubjectAsync(FieldPolicyPointExecution point, CancellationToken token)
    {
        if (point.SubjectKind == FieldPolicyPointRules.AssignedDefect)
        {
            var actual = await db.Defects.AsNoTracking().Where(x => x.Id == point.DefectId && x.ProjectId == point.ProjectId)
                .Select(x => new { x.Id, Version = EF.Property<byte[]>(x, "RowVersion") }).SingleOrDefaultAsync(token);
            if (actual is null) { Deny(409, "point_subject_unavailable"); }
            return new(point.SubjectKind, actual.Id, Version(actual.Version));
        }
        var source = await FindAsync(point.ProjectId, point.SourceId!.Value, false, token);
        if (source is null) Deny(409, "point_subject_unavailable");
        return new(point.SubjectKind, source.Id, Version(source.RowVersion));
    }
    private async Task<JsonElement> PolicyViewAsync(FieldPolicyPointExecution p, CancellationToken token)
    {
        var subject = await PolicySubjectAsync(p, token);
        var policy = p.PolicySetId is Guid policySetId
            ? await PolicySchemaAsync(p, policySetId, token)
            : (JsonElement?)null;
        var source = p.SourceId is Guid sourceId ? await FindAsync(p.ProjectId, sourceId, false, token) : null;
        var assessment = p.LatestAssessmentId is Guid id
            ? await PolicyEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.PointId == p.Id, token) : null;
        var referral = await PolicyReferrals.AsNoTracking().Where(x => x.PointId == p.Id && x.ProjectId == p.ProjectId)
            .OrderByDescending(x => x.SubmittedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(token);
        var startBinding = await PolicyPointExecutionBindingAsync(p, p.StartOriginId, "POINT_START", token);
        var finishBinding = await PolicyPointExecutionBindingAsync(p, p.FinishOriginId, "POINT_FINISH", token);
        DateTimeOffset? Claimed(RoadGuardSystem.BusinessObjects.Offline.OfflineOperationBinding? binding)
            => binding is null ? null : JsonSerializer.Deserialize<RoadGuardSystem.Repositories.Offline.OfflineOperationData>(binding.EnvelopeJson, Json)?.Point?.OccurredAt;
        var timeBasis = p.StartedAt is null ? "NOT_STARTED" :
            startBinding is null && finishBinding is null ? "ONLINE_SERVER_OBSERVED" :
            startBinding is not null && (p.FinishOriginId is null || finishBinding is not null) ? "OFFLINE_UNCERTAIN" : "MIXED_UNVERIFIED";
        var storedAssessment = assessment is null ? null : JsonSerializer.Deserialize<PolicyAssessmentStored>(assessment.PayloadJson, Json);
        JsonElement? evaluation = storedAssessment is null ? null : JsonSerializer.SerializeToElement(new
        {
            measurementReadiness = storedAssessment.Evaluation.GetProperty("measurementReadiness"),
            fastTrackDisposition = storedAssessment.Evaluation.GetProperty("fastTrackDisposition"),
            rules = storedAssessment.Evaluation.GetProperty("rules"),
            reasonCodes = storedAssessment.AdmissionReasons,
            executionAdmission = p.StartOriginId is not null ? "COMMITTED" : "NOT_GRANTED_UNTIL_START"
        }, Json);
        return JsonSerializer.SerializeToElement(new
        {
            p.Id,
            p.ProjectId,
            p.ParentTaskId,
            p.AssignmentId,
            p.CrewId,
            flowVersion = 3,
            authorityMode = "PROJECT_POLICY",
            p.SubjectKind,
            p.State,
            sourceState = source?.State,
            defectId = p.DefectId ?? source?.DefectId,
            version = Version(p.RowVersion),
            subjectVersion = subject,
            sourceVersion = source is null ? null : Version(source.RowVersion),
            p.AssignmentMode,
            policySetRevisionId = p.PolicySetId,
            p.CreatedAt,
            p.LatestAssessmentId,
            p.LatestSubmissionId,
            p.LatestReviewId,
            p.StartOriginId,
            p.FinishOriginId,
            p.StartedAt,
            p.FinishedAt,
            p.WindowExpiresAt,
            p.ConfirmedAt,
            p.ParentStartOriginId,
            p.OriginalStartedAt,
            policy,
            measurement = storedAssessment is null ? null : new
            {
                assessmentId = assessment!.Id,
                contentHash = assessment.ContentHash,
                storedAssessment.Facts,
                storedAssessment.Photos
            },
            executionTimeBasis = timeBasis,
            claimedStartedAt = Claimed(startBinding),
            claimedFinishedAt = Claimed(finishBinding),
            evaluation,
            normalReferral = referral is null ? null : new
            {
                referral.Id,
                measuredSubmissionId = referral.Id,
                referral.AssessmentId,
                referral.State,
                referral.DefectId,
                referral.SubmittedAt,
                referral.ReviewedAt,
                referral.ContentHash,
                version = Version(referral.RowVersion),
                measurementAccepted = referral.State == "ACCEPTED"
            }
        }, Json);
    }
    private async Task<JsonElement> PolicySchemaAsync(FieldPolicyPointExecution point, Guid policySetId, CancellationToken token)
    {
        var set = await PolicySets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == policySetId && x.ProjectId == point.ProjectId, token);
        if (set is null || set.RevokedAt is not null) Deny(409, "policy_snapshot_unavailable");
        var task = await db.FieldInspectionTasks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == point.ParentTaskId && x.ProjectId == point.ProjectId, token);
        if (task is null) Deny(409, "policy_snapshot_unavailable");
        var defectTypeCode = await db.Defects.AsNoTracking().Where(x => x.Id == task.DefectId && x.ProjectId == point.ProjectId)
            .Select(x => x.DefectTypeCode).SingleOrDefaultAsync(token);
        if (string.IsNullOrWhiteSpace(defectTypeCode)) Deny(409, "policy_snapshot_unavailable");
        var ids = set.Rules().Select(x => x.PolicyRevisionId).Distinct().ToArray();
        var policies = await db.Set<RepairPolicyRevision>().AsNoTracking().Include(x => x.Measurements)
            .Include(x => x.Revocations).Where(x => ids.Contains(x.Id) && x.ProjectId == point.ProjectId &&
                x.DefectTypeCode == defectTypeCode && x.PublishedAt <= clock.GetUtcNow()).ToArrayAsync(token);
        if (policies.Length != 1 || policies[0].IsRevoked || policies[0].Measurements.Count == 0)
            Deny(409, "policy_snapshot_unavailable");
        var revision = policies[0];
        return JsonSerializer.SerializeToElement(new
        {
            policySetRevisionId = set.Id,
            defectTypeCode = revision.DefectTypeCode,
            checklistVersion = revision.ChecklistVersion,
            measurements = revision.Measurements,
            stopConditions = revision.StopConditions
        }, Json);
    }
    private async Task<Mutation?> ExistingPolicyOrigin(Guid project, Guid point, Guid origin, string hash, CancellationToken token)
    {
        var prior = await PolicyEntries.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == project && x.OriginId == origin, token);
        if (prior is null) return null;
        if (prior.PointId != point || prior.ContentHash != hash) Deny(409, "origin_content_conflict");
        var receipt = await db.IdempotencyRecords.AsNoTracking().Where(x => x.ProjectId == project &&
            x.OperationId == prior.Id).Select(x => x.OutcomeJson).FirstOrDefaultAsync(token);
        if (receipt is not null) return JsonSerializer.Deserialize<Mutation>(receipt, Json)! with { Replayed = true };
        var signed = await db.Set<RoadGuardSystem.BusinessObjects.Offline.OfflineOperationResult>().AsNoTracking()
            .Where(x => x.ProjectId == project && x.EffectId == prior.Id && x.DurableAck)
            .FirstOrDefaultAsync(token);
        if (signed is null) Deny(409, "point_receipt_unavailable");
        return new(prior.Id, 201, signed.ResourceVersion!, JsonSerializer.Deserialize<JsonElement>(signed.OutcomeJson!), true);
    }
    public Task<RepairWorkflowResult> RecordPolicyPointAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldPolicyPointRecordInput input, string key, string parentVersion, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.RepairCrew, project, "policy.point.record", key, new { task, input, parentVersion },
            async ct => { await CrewParentAsync(actor, project, task, input.AssignmentId, ct); }, async ct =>
            {
                return await RecordPolicyPointCoreAsync(actor, project, task, input, parentVersion, ct);
            }, token);

    private async Task<Mutation> RecordPolicyPointCoreAsync(Guid actor, Guid project, Guid task,
        FieldPolicyPointRecordInput input, string parentVersion, CancellationToken token, PolicyPointTransport? transport = null)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Caller transaction required.");
        if (transport is null) await GuardPointOnlineOriginAsync(project, input.PointId, token);
        if (!PolicyPointsEnabled) Deny(404, "feature_disabled");
        var (parent, assignment) = await CrewParentAsync(actor, project, task, input.AssignmentId, token);
        if (!CanReport(parent.Status)) Deny(409, "point_parent_unavailable");
        var existing = await PolicyPoints.SingleOrDefaultAsync(x => x.Id == input.PointId, token);
        if (existing is not null)
        {
            if (existing.ProjectId != project || existing.ParentTaskId != task || existing.AssignmentId != assignment.Id ||
                existing.CrewId != actor || existing.SubjectKind != input.SubjectKind) Deny(409, "origin_content_conflict");
            var receipt = await db.IdempotencyRecords.AsNoTracking().Where(x => x.ProjectId == project &&
                x.OperationId == input.PointId && x.Operation == "field.observation.policy.point.record.v1")
                .Select(x => x.OutcomeJson).FirstOrDefaultAsync(token);
            if (receipt is null) Deny(409, "point_receipt_unavailable");
            return JsonSerializer.Deserialize<Mutation>(receipt, Json)! with { Replayed = true };
        }
        RequireVersion(parentVersion, parent.RowVersion);
        if (input.PointId == Guid.Empty || await Points.AnyAsync(x => x.Id == input.PointId, token) ||
            await Observations.AnyAsync(x => x.Id == input.PointId, token)) Deny(409, "point_identity_conflict");
        var intent = await db.Set<FieldPolicyTaskIntent>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.TaskId == task && x.ProjectId == project, token);
        if (parent.TaskMode == "CONDITIONAL_FT" &&
            (intent is null || intent.Mode != FieldPolicyPointRules.ConditionalRepair || intent.PolicySetId is null))
            Deny(409, "policy_intent_required");
        // A native repair already owns execution of its assigned Defect. Only new discoveries
        // on a NORMAL parent may enter the project-policy workflow.
        if (parent.TaskMode == "NORMAL" && input.SubjectKind != FieldPolicyPointRules.DiscoveredSource ||
            parent.TaskMode is not ("MEASURE_ONLY" or "NORMAL"))
            Deny(409, "point_parent_mode_not_supported");
        var mode = intent?.Mode ?? FieldPolicyPointRules.MeasureOnly;
        Guid? set = intent?.PolicySetId;
        if (parent.TaskMode == "NORMAL" && intent is null)
        {
            var now = clock.GetUtcNow();
            var sets = await PolicySets.AsNoTracking().Where(x => x.ProjectId == project &&
                x.PublishedAt <= now && x.EffectiveFrom <= now && x.EffectiveTo > now && x.RevokedAt == null)
                .Select(x => x.Id).Take(2).ToArrayAsync(token);
            if (sets.Length > 1) Deny(409, "policy_application_ambiguous");
            if (sets.Length == 1) { mode = FieldPolicyPointRules.ConditionalRepair; set = sets[0]; }
        }
        Guid? defect = null; Guid? observation = null;
        if (input.SubjectKind == FieldPolicyPointRules.AssignedDefect)
        {
            defect = parent.DefectId;
            if (await PolicyPoints.AnyAsync(x => x.ProjectId == project && x.ParentTaskId == task &&
                x.AssignmentId == assignment.Id && x.SubjectKind == input.SubjectKind && x.DefectId == defect, token))
                Deny(409, "assigned_point_already_recorded");
        }
        else if (input.SubjectKind == FieldPolicyPointRules.DiscoveredSource)
        {
            observation = input.PointId;
            Observations.Add(new FieldDiscovery(input.PointId, project, task, assignment.Id, actor, input.PointId, clock.GetUtcNow()));
        }
        else Deny(400, "validation_error");
        var row = FieldPolicyPointExecution.Record(input.PointId, project, task, assignment.Id, actor,
            input.SubjectKind, defect, observation, mode, set, clock.GetUtcNow());
        PolicyPoints.Add(row);
        Audit(actor, clock.GetUtcNow(), "policy_point_recorded", "FieldPolicyPointExecution", row.Id,
            "Record actual assigned subject or discovered source", input);
        await db.SaveChangesAsync(token);
        return Outcome(row.Id, 201, Version(row.RowVersion), await PolicyViewAsync(row, token));
    }

    public async Task<RepairWorkflowResult> ReadPolicyPointAsync(Guid actor, UserRoleCode role, Guid project, Guid? point,
        Guid? parentTask, string? state, int limit, Guid? after, CancellationToken token)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor or UserRoleCode.RepairCrew) ||
            !await HasAuthorityAsync(db, actor, role, project, clock.GetUtcNow(), token)) return new(403, "access_forbidden");
        var query = PolicyPoints.AsNoTracking().Where(x => x.ProjectId == project);
        if (role == UserRoleCode.RepairCrew) query = query.Where(x => x.CrewId == actor &&
            db.FieldInspectionAssignments.Any(a => a.Id == x.AssignmentId && a.AssignedToUserId == actor &&
                a.EndedAt == null && a.Status == FieldInspectionAssignmentStatus.Active));
        else query = query.Where(x => x.SubjectKind == FieldPolicyPointRules.AssignedDefect ||
            Observations.Any(o => o.Id == x.SourceId && o.State != "DRAFT"));
        if (role == UserRoleCode.Supervisor) query = query.Where(x => x.State == "CONFIRMED");
        if (point is Guid id)
        {
            var row = await query.SingleOrDefaultAsync(x => x.Id == id, token);
            return row is null ? new(404, "not_found") : new(200, Value: await PolicyViewAsync(row, token), Version: Version(row.RowVersion));
        }
        if (parentTask is Guid task) query = query.Where(x => x.ParentTaskId == task);
        if (state is not null) query = query.Where(x => x.State == state);
        if (after is Guid marker) query = query.Where(x => x.Id.CompareTo(marker) > 0);
        var rows = await query.OrderBy(x => x.Id).Take(limit + 1).ToArrayAsync(token);
        var views = new List<JsonElement>();
        foreach (var row in rows.Take(limit)) views.Add(await PolicyViewAsync(row, token));
        return new(200, Value: new { items = views, nextAfterId = rows.Length > limit ? rows[limit - 1].Id : (Guid?)null, limit });
    }

    public async Task<RepairWorkflowResult> ReadPolicyPointHistoryAsync(Guid actor, UserRoleCode role, Guid project,
        Guid point, Guid? after, CancellationToken token)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew)) return new(403, "access_forbidden");
        var allowed = await ReadPolicyPointAsync(actor, role, project, point, null, null, 1, null, token);
        if (allowed.Status != 200) return allowed;
        var entries = PolicyEntries.AsNoTracking().Where(x => x.PointId == point && x.ProjectId == project);
        if (after is Guid marker) entries = entries.Where(x => x.Id.CompareTo(marker) > 0);
        var rows = await entries.OrderBy(x => x.Id).Take(51).ToArrayAsync(token);
        return new(200, Value: new
        {
            point = allowed.Value,
            entries = rows.Take(50).Select(x => new
            {
                x.Id,
                x.OriginId,
                x.ActorId,
                x.Kind,
                serverRecordedAt = x.RecordedAt,
                x.ContentHash,
                payload = JsonSerializer.Deserialize<JsonElement>(x.PayloadJson)
            }),
            nextAfterEntryId = rows.Length > 50 ? rows[49].Id : (Guid?)null
        }, Version: allowed.Version);
    }
}
