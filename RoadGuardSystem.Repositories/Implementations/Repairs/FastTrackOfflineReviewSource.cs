using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

// Retrospective result review, not an execution grant or original-time verification.
internal static class FastTrackOfflineReviewSource
{
    internal sealed record Sources(string? Code, NormalOfflineReviewSource.Sources? Execution = null,
        RepairExecutionAuthorization? Authorization = null, RepairEligibilityAssessment? Eligibility = null,
        Guid? CoverageMappingId = null, FastTrackOfflineAuthorityReviewFact? AuthorityBatch = null,
        FastTrackTimeReconciliation? Reconciliation = null);

    internal static async Task<Sources> ReadAsync(RoadGuardDbContext db, TimeProvider clock, RepairItem item, CancellationToken token, bool reconciled = false)
    {
        if (item.Mode != RepairMode.FastTrack) return new("fast_track_offline_review_not_applicable");
        var source = await NormalOfflineReviewSource.ReadFastTrackAsync(db, clock, item, token, reconciled);
        if (source.Code is not null) return new(source.Code);
        var binding = source.Binding!; var start = source.Start!; var finish = source.Finish!;
        FastTrackOfflineAuthority? grant;
        try
        {
            var startGrant = source.StartAdmission is { } s ? FastTrackOfflineAuthority.Read(s.Snapshot) : null;
            var finishGrant = source.FinishAdmission is { } f ? FastTrackOfflineAuthority.Read(f.Snapshot) : null;
            grant = startGrant ?? finishGrant;
            if (grant is not null && (startGrant != finishGrant || !reconciled))
                return new("fast_track_offline_authority_source_invalid");
        }
        catch (Exception error) when (error is OfflineAdmissionRejectedException or JsonException)
        {
            return new("fast_track_offline_authority_source_invalid");
        }
        var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == binding.AuthorizationId && x.ProjectId == item.ProjectId && x.DefectId == item.DefectId &&
            x.TaskId == binding.TaskId && x.AssignmentId == binding.AssignmentId && x.CrewId == binding.CrewId &&
            x.PolicyRevisionId == binding.PolicyRevisionId && x.LocationVersion == binding.LocationVersion, token);
        if (authorization is null || authorization.FirstStartOriginId != start.FirstStartId || source.Attempt!.AuthorizationId != authorization.Id)
            return new("fast_track_offline_authority_source_invalid");
        FastTrackOfflineAuthorityReviewFact? authorityBatch = null;
        FastTrackTimeReconciliation? time;
        if (grant is not null)
        {
            var proof = await ReadAuthorityBatchAsync(db, clock, source, grant, authorization, token);
            if (proof.Code is not null) return new(proof.Code);
            authorityBatch = proof.Authority;
            time = proof.Reconciliation;
        }
        else
        {
            foreach (var value in new[] {
                await OfflineTimeAssessmentReadback.ReadAsync(db, item.ProjectId, start.Id, start.OriginId, binding.CrewId, binding.TaskId, binding.AssignmentId, start.ContentHash, token),
                await OfflineTimeAssessmentReadback.ReadAsync(db, item.ProjectId, finish.Id, finish.OriginId, binding.CrewId, binding.TaskId, binding.AssignmentId, finish.ContentHash, token) })
                if (value?.Status is "CONTRADICTORY" or "SOURCE_INVALID") return new("fast_track_offline_time_metadata_conflict");
            if (authorization.VerifiedStartedAt is not { } from || authorization.ExpiresAt is not { } to ||
                authorization.TimeProvenance == RepairTimeProvenance.Uncertain)
                return new("fast_track_offline_authority_source_invalid");
            time = reconciled ? FastTrackTimeReconciler.Evaluate(from, to, start, finish) : null;
            if (reconciled ? time?.Status is not ("ADMISSIONS_IN_WINDOW" or "FINISH_RECEIVED_AFTER_WINDOW") :
                !FastTrackOfflineAdmissionWindow.Contains(from, to, start.ServerReceivedAt, finish.ServerReceivedAt, start.ClaimedAt, finish.ClaimedAt))
                return new("fast_track_offline_original_window_conflict");
        }
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(binding.CrewId, UserRoleCode.RepairCrew, token) ||
            !await db.ProjectMembers.AsNoTracking().AnyAsync(x => x.ProjectId == item.ProjectId && x.UserId == binding.CrewId &&
                x.RoleCode == UserRoleCode.RepairCrew && x.Status == ProjectMemberStatus.Active && x.ValidFrom <= day && (x.ValidTo == null || x.ValidTo >= day), token))
            return new("repair_binding_not_current");
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().Include(x => x.Measurements).Include(x => x.Revocations)
            .SingleOrDefaultAsync(x => x.Id == binding.PolicyRevisionId && x.ProjectId == item.ProjectId, token);
        if (policy is null || policy.IsRevoked || policy.PublishedAt > (grant?.IssuedAt ?? start.ServerReceivedAt) ||
            RepairFtEligibility.PolicyHash(policy) != binding.PolicyContentHash || policy.ChecklistVersion != binding.ChecklistVersion)
            return new("fast_track_offline_policy_stale");
        var eligibility = await db.Set<RepairEligibilityAssessment>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == start.EligibilityAssessmentId && x.ProjectId == item.ProjectId && x.ItemId == item.Id && x.BindingId == binding.Id &&
            x.AssessmentId == start.AssessmentId && x.PolicyRevisionId == policy.Id && x.PolicyContentHash == binding.PolicyContentHash, token);
        if (eligibility is null || eligibility.RoadHandover != RepairFactState.Confirmed || eligibility.Coverage != RepairFactState.Confirmed ||
            eligibility.MissingReasonsJson != "[]" ||
            (authorityBatch is null
                ? eligibility.EvaluatedAt < authorization.VerifiedStartedAt || eligibility.EvaluatedAt >= authorization.ExpiresAt
                : eligibility.EvaluatedAt < authorityBatch.BatchReceivedAt || eligibility.EvaluatedAt > start.ServerReceivedAt))
            return new("fast_track_offline_eligibility_source_invalid");
        var obligation = await db.RepairObligations.AsNoTracking().Include(x => x.Scope).SingleAsync(x => x.Id == item.ObligationId, token);
        var responsibleProject = await ObligationResponsibilityScope.ResolveAsync(db, obligation.Id, obligation.ProjectId, token);
        // P1 checks coverage at grant issuance and still requires the resolver's current mapping and source.
        // Natural expiry does not invalidate work performed within the grant or shorten the sync window.
        var historical = await RoadCoverageResolver.Resolve(db, responsibleProject, obligation.Scope,
            grant?.IssuedAt ?? start.ServerReceivedAt, token);
        var current = grant is null
            ? await RoadCoverageResolver.Resolve(db, responsibleProject, obligation.Scope, clock.GetUtcNow(), token)
            : historical;
        if (!historical.PermitsExecution || !current.PermitsExecution || historical.Mapping is null || current.Mapping?.Id != historical.Mapping.Id ||
            eligibility.SourceMapping != "LD07_MAPPING:" + historical.Mapping.Id.ToString("D") ||
            eligibility.SourceFactsHash != RoadCoverageResolver.Hash(historical.Mapping) ||
            grant is not null && (grant.CoverageMappingId != historical.Mapping.Id || grant.CoverageSourceHash != eligibility.SourceFactsHash))
            return new("fast_track_offline_coverage_stale");
        return new(null, source, authorization, eligibility, historical.Mapping.Id, authorityBatch, time);
    }

    private static async Task<(string? Code, FastTrackOfflineAuthorityReviewFact? Authority, FastTrackTimeReconciliation? Reconciliation)>
        ReadAuthorityBatchAsync(RoadGuardDbContext db, TimeProvider clock, NormalOfflineReviewSource.Sources source, FastTrackOfflineAuthority grant,
            RepairExecutionAuthorization authorization, CancellationToken token)
    {
        const string invalid = "fast_track_offline_authority_source_invalid";
        var start = source.Start!;
        var finish = source.Finish!;
        var binding = source.Binding!;
        var assessment = source.Assessment!;
        if (source.StartAdmission is not { Mode: "DIRECT_SYNC", State: "COMMITTED" } a ||
            source.FinishAdmission is not { Mode: "DIRECT_SYNC", State: "COMMITTED" } b ||
            a.FastTrackAuthorityId != grant.AuthorityId || b.FastTrackAuthorityId != grant.AuthorityId ||
            a.BatchId != b.BatchId || a.ImporterId != grant.CrewId || b.ImporterId != grant.CrewId ||
            a.Batch.GrantId is not null || a.Batch.SourceDeviceRegistrationId != grant.DeviceRegistrationId ||
            grant.BindingId != binding.Id || grant.ItemId != binding.ItemId || authorization.Id != grant.AuthorityId ||
            authorization.Permission != RepairTaskMode.ConditionalFastTrack || authorization.IssuedAt > grant.IssuedAt ||
            grant.PolicyRevisionId != binding.PolicyRevisionId || grant.PolicyContentHash != binding.PolicyContentHash ||
            grant.LocationVersion != binding.LocationVersion || grant.ChecklistVersion != binding.ChecklistVersion)
            return (invalid, null, null);

        var time = FastTrackTimeReconciler.EvaluateOfflineAuthority(grant.IssuedAt, grant.ExecutionExpiresAt,
            grant.SyncDueAt, a.Batch.ReceivedAt, start, finish, a.FastTrackTimeEstimate(), b.FastTrackTimeEstimate());
        if (time.Status != "OFFLINE_AUTHORITY_BATCH_ADMITTED") return ("fast_track_offline_original_window_conflict", null, null);
        var signedAssessment = await NormalOfflineSignedSource.ReadCommittedBatchMemberAsync(db, binding, a, grant.AuthorityId,
            "REPAIR_ASSESSMENT", assessment.Id, assessment.OriginId, assessment.OperationOriginId, assessment.ContentHash, token);
        var rootId = source.Link!.FormalRootSubmissionId;
        var root = await db.Set<FieldInspectionSubmission>().AsNoTracking().SingleOrDefaultAsync(row =>
            row.Id == rootId && row.RootId == rootId && row.ProjectId == binding.ProjectId && row.TaskId == binding.TaskId &&
            row.AssignmentId == binding.AssignmentId && row.OriginalActorId == binding.CrewId && row.StartOriginId == start.FirstStartId, token);
        if (signedAssessment is null || root is null) return (invalid, null, null);
        var signedRoot = await NormalOfflineSignedSource.ReadCommittedBatchMemberAsync(db, binding, a, grant.AuthorityId,
            "FIELD_SUBMISSION", root.Id, root.OriginId, root.OperationOriginId, root.ContentHash, token);
        if (signedAssessment.Repair?.Assessment is not { } assessmentClaim ||
            signedRoot?.FieldSubmission is not { CaptureType: "REPAIR_CLAIM", Repaired: true } report ||
            !a.Operation.Dependencies.Contains(signedAssessment.OriginId) || !b.Operation.Dependencies.Contains(a.Operation.OriginId) ||
            !signedRoot.Dependencies.Contains(b.Operation.OriginId))
            return (invalid, null, null);
        var after = source.EvidenceFacts!.Where(evidence => evidence.Purpose == "AFTER" &&
            (report.Evidence ?? []).Any(capture => capture.Purpose == "AFTER" && evidence.CaptureOriginId == capture.CaptureOriginId &&
                string.Equals(evidence.Checksum, capture.ChecksumSha256, StringComparison.OrdinalIgnoreCase) &&
                evidence.ClaimedCapturedAt == capture.CapturedAt)).ToArray();
        if (after.Length == 0)
            return ("repair_review_after_evidence_required", null, null);
        var before = await ReadBeforeEvidenceAsync(db, clock, binding, assessment.Id, assessmentClaim, token);
        if (before.Length == 0)
            return ("repair_review_before_evidence_required", null, null);
        return (null, new(grant.AuthorityId, grant.IssuedAt, grant.ExecutionExpiresAt, grant.SyncDueAt,
            a.Batch.ReceivedAt, a.Batch.ReceivedAt.AddHours(24), before, after, grant.TaskDueAt,
            grant.TaskDueAt is { } dueAt ? a.Batch.ReceivedAt > dueAt : null), time);
    }

    internal static async Task<NormalOfflineReviewedEvidenceFact[]> ReadBeforeEvidenceAsync(RoadGuardDbContext db,
        TimeProvider clock, RepairFieldTaskBinding binding, Guid assessmentId, RepairMeasurementAssessmentData claim,
        CancellationToken token, Guid? fileId = null)
    {
        var stored = await db.Set<RepairMeasurementAssessment>().AsNoTracking().Where(row => row.Id == assessmentId)
            .SelectMany(row => row.Evidence).Where(row => row.Purpose == "BEFORE" && row.StateAtIntake == "VERIFIED" &&
                row.OriginalActorId == binding.CrewId && row.FileId != null && (fileId == null || row.FileId == fileId)).ToArrayAsync(token);
        var result = new List<NormalOfflineReviewedEvidenceFact>();
        var field = new FieldInspectionWorkflowRepository(db, new IdempotencyOperationService(db), clock);
        foreach (var evidence in stored.OrderBy(row => row.CaptureOriginId))
        {
            var signed = (claim.Evidence ?? []).SingleOrDefault(capture => capture.CaptureOriginId == evidence.CaptureOriginId &&
                capture.Purpose == "BEFORE" && capture.CapturedAt == evidence.CapturedAt &&
                string.Equals(capture.ChecksumSha256, evidence.ChecksumSha256, StringComparison.OrdinalIgnoreCase));
            if (signed is null) continue;
            try
            {
                var file = await field.ValidateRepairEvidenceInTransactionAsync(binding.TaskId,
                    signed with { FileId = evidence.FileId }, binding.CrewId, token);
                if (file.FileId == evidence.FileId && file.Checksum == evidence.ChecksumSha256 && file.FileVersion == evidence.FileVersion)
                    result.Add(new(evidence.Id, evidence.CaptureOriginId, file.FileId, file.FileVersion, file.Checksum, "BEFORE", evidence.CapturedAt));
            }
            catch (RepairFieldCoreRejectedException) { }
        }
        return result.ToArray();
    }
}
