using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairLateClaimRepository
{
    private async Task<Facts> FactsAsync(RepairFieldTaskBinding binding, RepairLateClaimSource.Sources source,
        RepairLateClaimSubmitInput input, CancellationToken ct)
    {
        var evidenceLimit = source.Authority is null ? 30 : 100;
        if (input.Evidence is null || input.Evidence.Length > evidenceLimit || input.Evidence.Any(x => x is null || x.FileId == Guid.Empty ||
            x.ChecksumSha256 is not { Length: 64 } || !x.ChecksumSha256.All(Uri.IsHexDigit) || x.CapturedAt == default) ||
            input.Evidence.Select(x => x.FileId).Distinct().Count() != input.Evidence.Length) Deny(400, "validation_error");
        var missing = new List<string>(); var evidence = new List<RepairLateClaimEvidenceView>();
        var view = source.View;
        if (!input.ClaimedCompleted) missing.Add("COMPLETION_DECLARATION_REQUIRED");
        if (source.Finish is null) missing.Add("SIGNED_FINISH_REQUIRED");
        if (view.ClaimedStartAt < view.OriginalWindowStart || view.ClaimedStartAt >= view.OriginalWindowEnd ||
            view.ClaimedStartAt > view.StartReceivedAt || view.ClaimedFinishAt is { } end &&
            (end < view.ClaimedStartAt || end >= view.OriginalWindowEnd || end > source.Finish!.Binding.FirstServerReceivedAt ||
                source.Finish.Binding.FirstServerReceivedAt < view.StartReceivedAt)) missing.Add("CLAIMED_TIME_WINDOW_CONFLICT");
        if (await db.Set<OfflineDeviceRevocation>().AnyAsync(x => x.DeviceRegistrationId == source.Start.Device.Id, ct))
            missing.Add("SOURCE_DEVICE_REVOKED");
        foreach (var origin in new[] { source.Start.Binding, source.Finish?.Binding }.OfType<OfflineOperationBinding>())
        {
            var assessment = await OfflineTimeAssessmentReadback.ReadAsync(db, binding.ProjectId, origin.EffectId, origin.OriginId,
                binding.CrewId, binding.TaskId, binding.AssignmentId, origin.CorePayloadHash, ct);
            if (assessment?.Status is "CONTRADICTORY" or "SOURCE_INVALID") missing.Add("SIGNED_TIME_METADATA_CONFLICT");
        }
        var item = await db.RepairItems.AsNoTracking().SingleAsync(x => x.Id == binding.ItemId, ct);
        var obligation = await db.RepairObligations.AsNoTracking().Include(x => x.Scope).SingleAsync(x => x.Id == item.ObligationId, ct);
        var assessmentSource = await db.Set<RepairMeasurementAssessment>().AsNoTracking().Include(x => x.Measurements)
            .SingleAsync(x => x.Id == view.AssessmentId, ct);
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().Include(x => x.Measurements).Include(x => x.Revocations)
            .SingleOrDefaultAsync(x => x.Id == binding.PolicyRevisionId, ct);
        var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleAsync(x => x.Id == view.AuthorizationId, ct);
        if (item.CurrentAssessmentId != assessmentSource.Id || item.ProposalPlanHash != binding.PlanHash ||
            assessmentSource.FirstStartId != obligation.OriginalCrewFirstStartId || policy?.PublishedAt > view.StartReceivedAt ||
            obligation.EffectiveResolutionDecisionId is not null || obligation.SafetyResolutionId is not null)
            missing.Add("CURRENT_REPAIR_SOURCE_CONFLICT");
        var responsible = await ObligationResponsibilityScope.ResolveAsync(db, obligation.Id, obligation.ProjectId, ct);
        // A natural expiry ends execution rights. The resolver still checks current sources and supersession for intake.
        var currentCoverage = await RoadCoverageResolver.Resolve(db, responsible, obligation.Scope,
            source.Authority?.IssuedAt ?? clock.GetUtcNow(), ct);
        var historicalCoverage = await RoadCoverageResolver.Resolve(db, responsible, obligation.Scope, view.ClaimedStartAt, ct);
        if (!historicalCoverage.PermitsExecution || historicalCoverage.Mapping?.Id != currentCoverage.Mapping?.Id)
            missing.Add("ORIGINAL_COVERAGE_UNAVAILABLE");
        if (source.Authority is { } authority && (currentCoverage.Mapping is not { } mapping ||
                mapping.Id != authority.CoverageMappingId || RoadCoverageResolver.Hash(mapping) != authority.CoverageSourceHash))
            missing.Add("ORIGINAL_COVERAGE_UNAVAILABLE");
        var prerequisites = await RepairFtEligibility.Missing(db, clock, item, binding, assessmentSource, policy, authorization,
            currentCoverage, ct, conditionalOfflineWindow: source.Authority is not null);
        missing.AddRange(prerequisites.Where(x => x is not ("EXECUTION_WINDOW_EXPIRED" or "EXECUTION_EXPIRED")));
        var signedAfter = source.Report?.Operation.FieldSubmission?.Evidence?.Where(x => x.Purpose == "AFTER").ToArray();
        var captured = source.Report is { } report && signedAfter is not null
            ? await db.Set<OfflineEvidenceCaptureReference>().AsNoTracking().Where(x => x.ProjectId == binding.ProjectId &&
                x.TaskId == binding.TaskId && x.AdmissionId == report.Admission.Id && x.BindingId == report.Binding.Id &&
                x.OriginalActorId == binding.CrewId && x.ActualUploaderId == binding.CrewId && x.Purpose == "AFTER").ToArrayAsync(ct)
            : [];
        var field = new FieldInspectionWorkflowRepository(db, new IdempotencyOperationService(db), clock);
        foreach (var declared in input.Evidence)
        {
            if (source.Report is { } signed && (signedAfter is null || !captured.Any(reference => signedAfter.Any(capture =>
                    RepairLateClaimSource.MatchesSignedAfter(signed.Admission.Id, signed.Binding.Id, capture, reference, declared)))))
                Deny(409, "late_claim_evidence_source_mismatch");
            var file = await new AnhHuyFactsRepository(db).GetFileAsync(declared.FileId, ct);
            if (file is null) Deny(409, "evidence_pending");
            var validated = await field.ValidateRepairEvidenceInTransactionAsync(binding.TaskId,
                new(Guid.NewGuid(), declared.FileId, "AFTER", declared.ChecksumSha256.ToLowerInvariant(), file.MediaType,
                    declared.CapturedAt, "POST_REPAIR_CAPTURE"), binding.CrewId, ct);
            if (declared.CapturedAt > clock.GetUtcNow() || declared.CapturedAt < (view.ClaimedFinishAt ?? view.ClaimedStartAt))
                Deny(409, "late_claim_evidence_time_conflict");
            evidence.Add(new(validated.FileId, validated.Checksum, validated.FileVersion, declared.CapturedAt));
        }
        if (evidence.Count == 0) missing.Add("VERIFIED_AFTER_REQUIRED");
        if (signedAfter is not null && evidence.Count != signedAfter.Length) missing.Add("SIGNED_AFTER_INCOMPLETE");
        return new(view, evidence.ToArray(), missing.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
    }
}
