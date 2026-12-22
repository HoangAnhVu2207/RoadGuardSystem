using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Repositories.Implementations.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private async Task<(FieldPolicyPointEntry Entry, PolicyAssessmentStored Stored)> PolicyAssessmentAsync(
        FieldPolicyPointExecution point, CancellationToken token)
    {
        var entry = await PolicyEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == point.LatestAssessmentId &&
            x.ProjectId == point.ProjectId && x.PointId == point.Id && x.Kind == "ASSESSMENT", token);
        if (entry is null) Deny(409, "point_assessment_required");
        return (entry, JsonSerializer.Deserialize<PolicyAssessmentStored>(entry.PayloadJson, Json)!);
    }
    private async Task<Guid> PolicyAcceptedDefectAsync(FieldPolicyPointExecution point, CancellationToken token)
    {
        Guid? defect = point.DefectId;
        if (point.SourceId is Guid sourceId)
        {
            var source = await FindAsync(point.ProjectId, sourceId, false, token);
            if (source?.State is not ("KEEP_NEW" or "LINK_EXISTING") || source.DefectId is null)
                Deny(409, "point_source_decision_required");
            defect = source.DefectId;
        }
        if (defect is null || !await db.Defects.AnyAsync(x => x.Id == defect && x.ProjectId == point.ProjectId &&
                x.Status != DefectStatus.Unknown && x.Status != DefectStatus.Rejected, token))
            Deny(409, "point_subject_unavailable");
        var assessment = await PolicyAssessmentAsync(point, token);
        if (!await db.Defects.AnyAsync(x => x.Id == defect && x.ProjectId == point.ProjectId &&
            x.DefectTypeCode == assessment.Stored.Facts.DefectTypeCode &&
            x.RoadSectionVersionId == assessment.Stored.Facts.Scope.RouteVersionId, token))
            Deny(409, "point_confirmed_source_scope_mismatch");
        return defect.Value;
    }
    private async Task PolicyResultReadyAsync(FieldPolicyPointExecution point, CancellationToken token)
    {
        var defect = await PolicyAcceptedDefectAsync(point, token);
        // Two unrelated pending sources can be linked to one defect after START.
        // Serialize PM decisions with START and NORMAL, retaining the losing submission for review.
        if (await PolicyPointExecutionBindingAsync(point, point.StartOriginId, "POINT_START", token) is null)
        {
            var facts = (await PolicyAssessmentAsync(point, token)).Stored.Facts;
            var parent = await ParentAsync(db, point.ProjectId, point.ParentTaskId, token);
            var scope = parent is not null && facts.LocationProof.ObservedSegmentId is Guid segment
                ? await PinnedScopeAsync(point.ProjectId, parent, segment, facts.Scope, token) : null;
            if (scope is null) Deny(409, "point_confirmed_source_scope_mismatch");
            await RepairWorkflowRepository.LockDiscoveryRoadAsync(db, point.ProjectId, scope.PhysicalRoadId, token);
            if (await RepairWorkflowRepository.SameWorkScopeConflictAsync(db, point.ProjectId, scope, defect,
                point.SourceId, point.Id, token, finalizing: true))
                Deny(409, "point_admission_denied", new[] { "FIELD_SCOPE_CONFLICT" });
        }
        if (point.StartedAt is null || point.FinishedAt is null || point.WindowExpiresAt is null ||
            point.FinishedAt >= point.WindowExpiresAt &&
                (await PolicyPointExecutionBindingAsync(point, point.StartOriginId, "POINT_START", token) is null ||
                 await PolicyPointExecutionBindingAsync(point, point.FinishOriginId, "POINT_FINISH", token) is null)) Deny(409, "point_execution_time_not_compliant");
        var entry = await PolicyEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == point.LatestSubmissionId &&
            x.PointId == point.Id && x.ProjectId == point.ProjectId && x.Kind == "SUBMISSION", token);
        if (entry is null) Deny(409, "point_submission_required");
        var submitted = JsonSerializer.Deserialize<FieldPointResultInput>(entry.PayloadJson, Json)!;
        var photos = await PolicyPhotosAsync(point, submitted.Photos, token);
        if (PolicyPhotoCounts(photos, true).Length != 0) Deny(409, "point_evidence_incomplete");
    }
    public Task<RepairWorkflowResult> ExecutePolicyPointAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldPointCommand command, string key, string version, CancellationToken token)
        => WriteAsync(actor, role, command.Action is "review" or "confirm" or "dispose" or "stop" or "measurement-review"
                ? UserRoleCode.ProjectManager : UserRoleCode.RepairCrew, project, "policy.point." + command.Action,
            key, new { point, command, version }, ct => PolicyPointGuardAsync(actor, role, project, point, ct),
            ct => ApplyPolicyPointAsync(actor, role, project, point, command, version, ct), token);

    private async Task<Mutation> ApplyPolicyPointAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        FieldPointCommand command, string version, CancellationToken ct, PolicyPointTransport? transport = null)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Caller transaction required.");
        if (command.OriginId == Guid.Empty) Deny(400, "validation_error");
        if (transport is null) await GuardPointOnlineOriginAsync(project, command.OriginId, ct);
        var hash = transport?.CoreHash ?? RoadCoverageResolver.Hash(new { pointId, actor, command });
        if (await ExistingPolicyOrigin(project, pointId, command.OriginId, hash, ct) is { } replay) return replay;
        var point = await PolicyPointAsync(project, pointId, ct);
        RequireVersion(version, point.RowVersion);
        var now = clock.GetUtcNow();
        var id = transport?.EffectId ?? Guid.NewGuid();
        var admissionPath = transport is null ? PolicyAdmissionPath.DirectOnline : PolicyAdmissionPath.SignedOffline;
        object payload = command.Input;
        string kind;
        string[] reasons = [];
        switch (command.Action)
        {
            case "assess" when command.Input is FieldPolicyPointAssessmentInput input:
                {
                    if (point.State is not ("RECORDED" or "ASSESSED" or "NORMAL_REFERRED")) Deny(409, "invalid_state_transition");
                    if (point.State == "NORMAL_REFERRED" && await PolicyReferrals.AnyAsync(x =>
                        x.PointId == point.Id && x.AssessmentId == point.LatestAssessmentId &&
                        (x.State == "PENDING_REVIEW" || x.State == "ACCEPTED"), ct))
                        Deny(409, "point_measurement_sealed");
                    var assessed = await EvaluatePolicyPointAsync(point, input.Facts, input.Photos, admissionPath, false, ct);
                    point.Assess(id); payload = assessed; reasons = assessed.AdmissionReasons; kind = "ASSESSMENT"; break;
                }
            case "start" when command.Input is FieldPointExecutionInput input:
                {
                    if (!PolicyPointsEnabled) Deny(404, "feature_disabled");
                    if (point.State != "ASSESSED" || input.DependencyId != point.LatestAssessmentId)
                        Deny(409, "point_dependency_mismatch");
                    var previous = await PolicyAssessmentAsync(point, ct);
                    if (previous.Stored.SubjectVersion != await PolicySubjectAsync(point, ct))
                        Deny(409, "point_subject_changed");
                    var current = await EvaluatePolicyPointAsync(point, previous.Stored.Facts, previous.Stored.Photos, admissionPath, false, ct);
                    var evaluation = current.Evaluation.Deserialize<PolicyPointEvaluation>(Json)!;
                    if (current.PolicyRevisionId != previous.Stored.PolicyRevisionId ||
                        current.PolicySetId != previous.Stored.PolicySetId) Deny(409, "point_policy_changed");
                    if (!evaluation.Eligible || current.AdmissionReasons.Length != 0)
                        Deny(409, "point_admission_denied", current.AdmissionReasons);
                    var window = await PolicyWindowAsync(point, ct);
                    if (transport is not null)
                    {
                        if (transport.ParentStartOriginPin != window.ParentStartOriginId || transport.PolicySetPin != point.PolicySetId ||
                            transport.SnapshotExpiresAt is null) Deny(409, "point_snapshot_window_not_prepared");
                        var snapshotEnd = transport.SnapshotExpiresAt.Value;
                        window = FieldPointWindow.Inherit(window.ParentStartOriginId, window.OriginalStartAt, window.ParentExpiresAt,
                            window.GrantStartsAt, snapshotEnd < window.ExpiresAt ? snapshotEnd : window.ExpiresAt);
                        if (transport.ClaimedOccurredAt is not DateTimeOffset claimed || !window.Allows(claimed) || claimed > now)
                            Deny(409, "point_offline_time_bounds_unavailable");
                    }
                    point.Start(command.OriginId, input.DependencyId, window, now);
                    kind = "START"; break;
                }
            case "finish" when command.Input is FieldPointExecutionInput input:
                {
                    if (point.State != "IN_PROGRESS" || point.StartOriginId != input.DependencyId)
                        Deny(409, "point_dependency_mismatch");
                    await CrewParentAsync(actor, project, point.ParentTaskId, point.AssignmentId, ct);
                    if (transport is not null)
                    {
                        var original = await PolicyPointExecutionBindingAsync(point, point.StartOriginId, "POINT_START", ct);
                        var declared = original is null ? null : JsonSerializer.Deserialize<OfflineOperationData>(original.EnvelopeJson, Json)?.Point;
                        if (declared?.OccurredAt is not DateTimeOffset from || transport.ClaimedOccurredAt is not DateTimeOffset claimed ||
                            claimed < from || claimed > now || claimed >= point.WindowExpiresAt)
                            Deny(409, "point_offline_time_bounds_unavailable");
                    }
                    point.Finish(input.OriginId, input.DependencyId, now); kind = "FINISH"; break;
                }
            case "submit" when command.Input is FieldPointResultInput input:
                {
                    if (point.State is not ("FINISHED" or "SUPPLEMENT_REQUIRED") ||
                        input.AssessmentId != point.LatestAssessmentId || input.StartOriginId != point.StartOriginId ||
                        input.FinishOriginId != point.FinishOriginId) Deny(409, "point_dependency_mismatch");
                    await CrewParentAsync(actor, project, point.ParentTaskId, point.AssignmentId, ct);
                    var assessment = await PolicyAssessmentAsync(point, ct);
                    var photos = await PolicyPhotosAsync(point, input.Photos, ct);
                    var expected = assessment.Stored.Photos.Select(x => (x.FileId, x.CaptureOriginId, x.Purpose, x.ChecksumSha256, x.FileVersion)).ToHashSet();
                    var selected = photos.Where(x => x.Purpose != "AFTER")
                        .Select(x => (x.FileId, x.CaptureOriginId, x.Purpose, x.ChecksumSha256, x.FileVersion)).ToHashSet();
                    if (!expected.SetEquals(selected)) Deny(409, "point_started_evidence_immutable");
                    if (PolicyPhotoCounts(photos, true).Length != 0) Deny(409, "point_evidence_incomplete");
                    point.Submit(id); kind = "SUBMISSION"; break;
                }
            case "review" when command.Input is FieldPointReviewInput input:
                {
                    if (point.State != "PENDING_REVIEW" || point.LatestSubmissionId != input.SubmissionId ||
                        input.Decision is not ("ACCEPT" or "REQUEST_SUPPLEMENT" or "REJECT") || !HasText(input.Reason, 1000))
                        Deny(409, "invalid_state_transition");
                    // Online policy points never accept an offline exception payload as proof of actual time.
                    if (input.Decision != "ACCEPT" && input.OfflineAcceptance is not null) Deny(400, "validation_error");
                    if (input.Decision == "ACCEPT")
                    {
                        await PolicyResultReadyAsync(point, ct);
                        await PolicyPointOfflineAcceptanceAsync(point, input.OfflineAcceptance, input.Reason, ct);
                    }
                    point.Review(id, input.SubmissionId, input.Decision);
                    db.Entry(point).Property(x => x.State).IsModified = true;
                    kind = input.Decision switch { "ACCEPT" => "REVIEWED", "REQUEST_SUPPLEMENT" => "SUPPLEMENT_REQUIRED", _ => "RESULT_REJECTED" };
                    break;
                }
            case "confirm" when command.Input is FieldPointFinalInput input:
                {
                    if (point.State != "PENDING_REVIEW" || point.LatestReviewId != input.ReviewId || !HasText(input.Reason, 1000))
                        Deny(409, "point_review_not_current");
                    var review = await PolicyEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.ReviewId &&
                        x.PointId == pointId && x.ProjectId == project && x.Kind == "REVIEWED", ct);
                    if (review is null) Deny(409, "point_review_not_current");
                    var original = await db.IdempotencyRecords.AsNoTracking().Where(x => x.ProjectId == project && x.OperationId == review.Id)
                        .Select(x => x.OutcomeJson).SingleOrDefaultAsync(ct);
                    if (original is null || JsonSerializer.Deserialize<Mutation>(original, Json)!.Version != Version(point.RowVersion))
                        Deny(409, "point_review_not_current");
                    await PolicyResultReadyAsync(point, ct);
                    var acceptedReview = JsonSerializer.Deserialize<FieldPointReviewInput>(review.PayloadJson, Json)!;
                    await PolicyPointOfflineAcceptanceAsync(point, acceptedReview.OfflineAcceptance, acceptedReview.Reason, ct);
                    point.Confirm(input.ReviewId, await PolicyAcceptedDefectAsync(point, ct), now);
                    kind = "CONFIRMED"; break;
                }
            case "normal-referral" when command.Input is FieldPolicyNormalReferralInput input:
                {
                    if (point.StartOriginId is not null || point.LatestAssessmentId != input.AssessmentId ||
                        point.State is not ("ASSESSED" or "NORMAL_REFERRED")) Deny(409, "invalid_state_transition");
                    if (input.SubjectVersion != await PolicySubjectAsync(point, ct)) Deny(409, "point_subject_changed");
                    var assessment = await PolicyAssessmentAsync(point, ct);
                    if (assessment.Stored.SubjectVersion != input.SubjectVersion) Deny(409, "point_subject_changed");
                    var current = await EvaluatePolicyPointAsync(point, assessment.Stored.Facts, assessment.Stored.Photos, admissionPath, false, ct);
                    var evaluation = current.Evaluation.Deserialize<PolicyPointEvaluation>(Json)!;
                    if (evaluation.MeasurementReadiness != "READY" ||
                        evaluation.FastTrackDisposition is not ("NORMAL_CANDIDATE" or "ELIGIBLE"))
                        Deny(409, "point_measurement_incomplete", current.AdmissionReasons);
                    if (await PolicyReferrals.AnyAsync(x => x.PointId == pointId && x.AssessmentId == input.AssessmentId, ct))
                        Deny(409, "point_measurement_already_submitted");
                    PolicyReferrals.Add(FieldPolicyNormalReferral.Submit(id, project, pointId, input.AssessmentId,
                        input.OriginId, actor, point.DefectId, JsonSerializer.Serialize(input.SubjectVersion, Json),
                        assessment.Entry.ContentHash, now));
                    point.ReferNormal(input.AssessmentId); kind = "NORMAL_REFERRAL"; break;
                }
            case "measurement-review" when command.Input is FieldPolicyMeasurementReviewInput input:
                {
                    if (point.StartOriginId is not null || point.State != "NORMAL_REFERRED" || !HasText(input.Reason, 1000) ||
                        input.Decision is not ("CONFIRM" or "REQUEST_SUPPLEMENT" or "REJECT"))
                        Deny(409, "invalid_state_transition");
                    if (input.SubjectVersion != await PolicySubjectAsync(point, ct)) Deny(409, "point_subject_changed");
                    var referral = await PolicyReferrals.SingleOrDefaultAsync(x => x.Id == input.MeasuredSubmissionId &&
                        x.ProjectId == project && x.PointId == pointId, ct);
                    if (referral is null || referral.State != "PENDING_REVIEW" || referral.AssessmentId != point.LatestAssessmentId)
                        Deny(409, "point_measurement_not_current");
                    if (input.Decision == "CONFIRM")
                    {
                        var assessment = await PolicyAssessmentAsync(point, ct);
                        var current = await EvaluatePolicyPointAsync(point, assessment.Stored.Facts, assessment.Stored.Photos,
                            admissionPath, true, ct);
                        if (current.Evaluation.Deserialize<PolicyPointEvaluation>(Json)!.MeasurementReadiness != "READY")
                            Deny(409, "point_measurement_incomplete");
                    }
                    referral.Review(actor, input.Decision == "CONFIRM" ? await PolicyAcceptedDefectAsync(point, ct) : null,
                        input.Decision, input.Reason, now);
                    db.Entry(point).Property(x => x.State).IsModified = true;
                    kind = "MEASUREMENT_REVIEW"; break;
                }
            case "incident" when command.Input is FieldPointIncidentInput input:
                {
                    if (point.StartOriginId != input.StartOriginId || point.State is not
                        ("IN_PROGRESS" or "FINISHED" or "PENDING_REVIEW" or "SUPPLEMENT_REQUIRED"))
                        Deny(409, "point_dependency_mismatch");
                    if (!HasText(input.Reason, 1000) || input.Photos is null || input.Photos.Length > 5 ||
                        input.Photos.Any(x => x.Purpose != "AFTER")) Deny(400, "validation_error");
                    await PolicyPhotosAsync(point, input.Photos, ct);
                    point.Incident(input.StartOriginId); kind = "INCIDENT"; break;
                }
            case "stop" when command.Input is FieldPointStopInput input:
                {
                    if (point.StartOriginId != input.StartOriginId || point.State is not
                        ("IN_PROGRESS" or "FINISHED" or "PENDING_REVIEW" or "SUPPLEMENT_REQUIRED") || !HasText(input.Reason, 1000))
                        Deny(409, "invalid_state_transition");
                    point.Incident(input.StartOriginId); kind = "STOP_ORDER"; break;
                }
            case "dispose" when command.Input is FieldPointDispositionInput input:
                {
                    if (point.State != "INCIDENT_REVIEW" || !HasText(input.Reason, 1000) ||
                        input.Disposition is not ("NORMAL_REQUIRED" or "SOURCE_REJECTED")) Deny(409, "invalid_state_transition");
                    var incident = await PolicyEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.IncidentId &&
                        x.ProjectId == project && x.PointId == pointId &&
                        (x.Kind == "INCIDENT" || x.Kind == "STOP_ORDER" || x.Kind == "RESULT_REJECTED"), ct);
                    if (incident is null) Deny(409, "point_incident_required");
                    if (input.Disposition == "NORMAL_REQUIRED") await PolicyAcceptedDefectAsync(point, ct);
                    else
                    {
                        var source = point.SourceId is Guid sid ? await FindAsync(project, sid, false, ct) : null;
                        if (source?.State != "REJECT" || source.DefectId is not null) Deny(409, "point_source_decision_required");
                    }
                    point.Dispose(input.Disposition); kind = "DISPOSITION"; break;
                }
            default: Deny(400, "validation_error"); return null!;
        }
        var entry = FieldPolicyPointEntry.Create(id, project, pointId, actor, command.OriginId, kind,
            JsonSerializer.Serialize(payload, Json), hash, now);
        PolicyEntries.Add(entry);
        if (kind is "SUBMISSION" or "NORMAL_REFERRAL" or "SUPPLEMENT_REQUIRED" or "CONFIRMED" or
            "INCIDENT" or "STOP_ORDER" or "RESULT_REJECTED" or "DISPOSITION")
        {
            var messageType = kind switch
            {
                "SUBMISSION" or "NORMAL_REFERRAL" => "field.point.submitted.v1",
                "SUPPLEMENT_REQUIRED" => "field.point.supplement_requested.v1",
                "INCIDENT" => "field.point.incident.v1",
                "STOP_ORDER" => "field.point.stopped.v1",
                "RESULT_REJECTED" => "field.point.result_rejected.v1",
                "DISPOSITION" => "field.point.disposition.v1",
                _ => "field.point.confirmed.v1"
            };
            var eventKind = kind switch
            {
                "SUBMISSION" or "NORMAL_REFERRAL" => "SUBMITTED",
                "SUPPLEMENT_REQUIRED" => "SUPPLEMENT",
                "INCIDENT" => "INCIDENT",
                "STOP_ORDER" => "STOPPED",
                "RESULT_REJECTED" => "RESULT_REJECTED",
                "DISPOSITION" => "DISPOSITION",
                _ => "CONFIRMED"
            };
            db.OutboxMessages.Add(OutboxMessage.Create(id, messageType, now, null,
                JsonSerializer.Serialize(new H6StoredEvent(1, id, eventKind, project, "FieldRepairPoint", pointId, id,
                    now, id, kind is "SUPPLEMENT_REQUIRED" or "RESULT_REJECTED" or "DISPOSITION" or "STOP_ORDER" ? point.CrewId : null), Json)));
        }
        // Persist immutable entry before moving aggregate pointers; the SQL guard validates actual context.
        db.ChangeTracker.DetectChanges();
        var tracked = db.Entry(point);
        var pending = tracked.CurrentValues.Clone();
        var originalValues = tracked.OriginalValues.Clone();
        var modified = tracked.Properties.Where(x => x.IsModified).Select(x => x.Metadata.Name).ToArray();
        tracked.State = EntityState.Unchanged;
        await db.SaveChangesAsync(ct);
        tracked.CurrentValues.SetValues(pending);
        tracked.OriginalValues.SetValues(originalValues);
        foreach (var property in modified) tracked.Property(property).IsModified = true;
        Audit(actor, now, "field_policy_point_" + command.Action, "FieldPolicyPointExecution", pointId,
            "Policy point " + kind, new { entry.Id, point.State });
        await db.SaveChangesAsync(ct);
        return Outcome(id, 201, Version(point.RowVersion), new { entryId = id, point = await PolicyViewAsync(point, ct), reasonCodes = reasons });
    }

    public Task<RepairWorkflowResult> SubmitPolicyPointSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldDiscoverySubmitInput input, string key, string version, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.RepairCrew, project, "policy.point.source", key,
            new { point, input, version }, ct => PolicyPointGuardAsync(actor, role, project, point, ct), async ct =>
            {
                return await SubmitPolicyPointSourceCoreAsync(actor, project, point, input, version, ct);
            }, token);
    private sealed record PolicyPointTransport(Guid AdmissionId, Guid EffectId, string CoreHash, Guid CallerId,
        DateTimeOffset? ClaimedOccurredAt, Guid? ParentStartOriginPin = null, DateTimeOffset? SnapshotExpiresAt = null,
        Guid? PolicySetPin = null);
    private async Task<Mutation> SubmitPolicyPointSourceCoreAsync(Guid actor, Guid project, Guid point,
        FieldDiscoverySubmitInput input, string version, CancellationToken token, PolicyPointTransport? transport = null)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Caller transaction required.");
        if (transport is null) await GuardPointOnlineOriginAsync(project, input.OriginId, token);
        var current = await PolicyPointAsync(project, point, token);
        if (current.SourceId is null) Deny(409, "assigned_point_uses_existing_defect");
        var source = (await FindAsync(project, current.SourceId.Value, true, token))!;
        var hash = transport?.CoreHash ?? RoadCoverageResolver.Hash(new { kind = "POLICY_POINT_SOURCE", actor, point, input });
        if (await OriginAsync(project, input.OriginId, hash, token) is { } replay) return replay;
        RequireVersion(version, source.RowVersion);
        if (source.State is not ("DRAFT" or "SUPPLEMENT_REQUIRED") || current.State == "CONFIRMED")
            Deny(409, "invalid_state_transition");
        var (parent, assignment) = await CrewParentAsync(actor, project, current.ParentTaskId, current.AssignmentId, token);
        if (!CanReport(parent.Status)) Deny(409, "point_parent_unavailable");
        ValidateSubmission(input, clock.GetUtcNow());
        if (input.GrantId is not null || input.ObservedAt < assignment.AssignedAt) Deny(400, "validation_error");
        if (!await db.DefectTypes.AnyAsync(x => x.Code == input.DefectTypeCode && x.IsActive, token)) Deny(400, "defect_type_invalid");
        var id = transport?.EffectId ?? Guid.NewGuid();
        var photos = transport is null ? await VerifiedEvidenceAsync(source, id, input.Evidence ?? [], token)
            : await PolicyOfflineSourceEvidenceAsync(current, id, input.Evidence ?? [], token);
        var entry = new FieldDiscoveryEntry(id, project, source.Id, actor, input.OriginId, "SUBMISSION",
            JsonSerializer.Serialize(input, Json), hash, "[\"POINT_EXECUTION_ASSESSMENT_REQUIRED\"]", clock.GetUtcNow());
        Entries.Add(entry); db.Set<FieldDiscoveryEvidence>().AddRange(photos);
        source.RecordSubmission(id, false);
        db.OutboxMessages.Add(OutboxMessage.Create(id, "field.observation.submitted.v1", entry.RecordedAt, null,
            JsonSerializer.Serialize(new H6StoredEvent(1, id, "SUBMITTED", project, "FieldObservation",
                point, id, entry.RecordedAt, id), Json)));
        if (current.State is not ("NORMAL_REQUIRED" or "SOURCE_REJECTED")) db.Entry(current).Property(x => x.State).IsModified = true;
        Audit(actor, clock.GetUtcNow(), "policy_point_source_submitted", "FieldDiscovery", source.Id,
            "Publish actual discovered source without manual grant or repair admission", new { entry.Id });
        await db.SaveChangesAsync(token);
        return await SaveOutcomeAsync(source, entry, token);
    }
}
