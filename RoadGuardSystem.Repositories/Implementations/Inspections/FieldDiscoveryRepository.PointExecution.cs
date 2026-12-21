using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    public Task<RepairWorkflowResult> ExecutePointAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        FieldPointCommand command, string key, string version, CancellationToken token)
    {
        var pm = command.Action is "review" or "confirm" or "dispose" or "stop";
        return WriteAsync(actor, role, pm ? UserRoleCode.ProjectManager : UserRoleCode.RepairCrew, project,
            "point." + command.Action, key, new { pointId, command, version },
            ct => GuardObservationAsync(actor, role, project, pointId, ct),
            ct => ApplyPointCommandCoreAsync(actor, role, project, pointId, command, version, ct), token);
    }

    private sealed record PointTransport(Guid AdmissionId, Guid EffectId, string CoreHash, Guid CallerId,
        DateTimeOffset? ClaimedOccurredAt, Guid? ParentStartOriginPin = null, DateTimeOffset? SnapshotExpiresAt = null, string? RecordPointVersion = null);

    private async Task<Mutation> ApplyPointCommandCoreAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        FieldPointCommand command, string version, CancellationToken ct, PointTransport? transport = null)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Point writes require the caller transaction.");
        if (transport is null) await GuardPointOnlineOriginAsync(project, command.OriginId, ct);
        if (command.OriginId == Guid.Empty) Deny(400, "validation_error");
        var source = (await FindAsync(project, pointId, true, ct))!;
        var point = await Points.FromSqlInterpolated($"SELECT * FROM [FieldRepairPoints] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={pointId}")
            .SingleOrDefaultAsync(x => x.ProjectId == project, ct);
        if (point is null) Deny(404, "not_found");
        var hash = transport?.CoreHash ?? RoadCoverageResolver.Hash(new { pointId, actor, command });
        var prior = await db.Set<FieldRepairPointEntry>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProjectId == project && x.OriginId == command.OriginId, ct);
        if (prior is not null)
        {
            if (prior.PointId != pointId || prior.ActorId != actor || prior.ContentHash != hash) Deny(409, "origin_content_conflict");
            var receipt = await db.Set<FieldRepairPointReceipt>().AsNoTracking().SingleAsync(x => x.EntryId == prior.Id, ct);
            return JsonSerializer.Deserialize<Mutation>(receipt.OutcomeJson, Json)! with { Replayed = true };
        }
        RequireVersion(version, point.RowVersion);
        var now = clock.GetUtcNow(); var id = transport?.EffectId ?? Guid.NewGuid();
        string kind; string[] missing = []; FieldRepairPointEvidence[] photos = [];
        switch (command.Action)
        {
            case "assess" when command.Input is FieldPointAssessmentInput input:
                {
                    if (point.State is not ("RECORDED" or "ASSESSED") || input.Source is null ||
                        input.Source.OriginId != input.OriginId || input.Source.Evidence is { Length: > 0 }) Deny(409, "invalid_state_transition");
                    var (parent, assignment) = await CrewParentAsync(actor, project, point.ParentTaskId, point.ParentAssignmentId, ct);
                    ValidateSubmission(input.Source, now);
                    if (input.Source.ObservedAt < assignment.AssignedAt || !CanReport(parent.Status)) Deny(409, "point_parent_unavailable");
                    if (!await db.DefectTypes.AnyAsync(x => x.Code == input.Source.DefectTypeCode && x.IsActive, ct)) Deny(400, "defect_type_invalid");
                    photos = await PointPhotosAsync(point, id, input.Photos, ct);
                    missing = await PointAdmissionAsync(point, source, parent, input.Source, photos, now, ct);
                    point.Assess(id, actor); kind = "ASSESSMENT"; break;
                }
            case "start" when command.Input is FieldPointExecutionInput input:
                {
                    if (point.State != "ASSESSED" || point.LatestAssessmentId != input.DependencyId) Deny(409, "invalid_state_transition");
                    var (parent, _) = await CrewParentAsync(actor, project, point.ParentTaskId, point.ParentAssignmentId, ct);
                    if (source.State is not ("PENDING_PM" or "KEEP_NEW" or "LINK_EXISTING"))
                        Deny(409, "point_source_publication_required");
                    var assessment = await PointAssessmentAsync(point, ct);
                    photos = await RecheckPointPhotosAsync(point, id, assessment.Entry.Id, ct);
                    missing = await PointAdmissionAsync(point, source, parent, assessment.Input.Source, photos, now, ct);
                    if (missing.Length != 0) Deny(409, "point_admission_denied", missing);
                    var grant = (await FindGrantAsync(project, parent.Id, assessment.Input.Source.GrantId!.Value, ct))!;
                    var window = await FieldPointWindowResolver.ResolveAsync(db, source, grant, ct);
                    var effective = window.Window!;
                    if (transport is not null)
                    {
                        if (transport.ParentStartOriginPin != effective.ParentStartOriginId || transport.SnapshotExpiresAt is null)
                            Deny(409, "point_snapshot_window_not_prepared");
                        var pinnedExpiry = transport.SnapshotExpiresAt.GetValueOrDefault();
                        effective = FieldPointWindow.Inherit(effective.ParentStartOriginId, effective.OriginalStartAt,
                            effective.ParentExpiresAt, effective.GrantStartsAt,
                            pinnedExpiry < effective.ExpiresAt ? pinnedExpiry : effective.ExpiresAt);
                        if (transport.ClaimedOccurredAt is not DateTimeOffset claimed || !effective.Allows(claimed) || claimed > now)
                            Deny(409, "point_offline_time_bounds_unavailable");
                    }
                    point.Start(input.OriginId, assessment.Entry.Id, actor, effective, now);
                    photos = []; kind = "START"; break;
                }
            case "finish" when command.Input is FieldPointExecutionInput input:
                {
                    if (point.State != "IN_PROGRESS" || input.DependencyId != point.StartOriginId) Deny(409, "invalid_state_transition");
                    await CrewParentAsync(actor, project, point.ParentTaskId, point.ParentAssignmentId, ct);
                    if (transport is not null)
                    {
                        var startBinding = await PointExecutionBindingAsync(point, point.StartOriginId, "POINT_START", ct);
                        var signedStart = startBinding is null ? null : JsonSerializer.Deserialize<RoadGuardSystem.Repositories.Offline.OfflineOperationData>(startBinding.EnvelopeJson, Json)?.Point;
                        if (transport.ClaimedOccurredAt is not DateTimeOffset claimed || signedStart?.OccurredAt is not DateTimeOffset from ||
                            claimed < from || claimed > now || claimed >= point.OriginalWindowExpiresAt)
                            Deny(409, "point_offline_time_bounds_unavailable");
                    }
                    point.Finish(input.OriginId, input.DependencyId, actor, now); kind = "FINISH"; break;
                }
            case "submit" when command.Input is FieldPointResultInput input:
                {
                    if (point.State is not ("FINISHED" or "SUPPLEMENT_REQUIRED") || input.AssessmentId != point.LatestAssessmentId ||
                        input.StartOriginId != point.StartOriginId || input.FinishOriginId != point.FinishOriginId) Deny(409, "point_dependency_mismatch");
                    await CrewParentAsync(actor, project, point.ParentTaskId, point.ParentAssignmentId, ct);
                    photos = await PointPhotosAsync(point, id, input.Photos, ct);
                    var before = await db.Set<FieldRepairPointEvidence>().AsNoTracking().Where(x => x.EntryId == point.LatestAssessmentId).ToArrayAsync(ct);
                    var pinned = before.Select(x => (x.FileId, x.CaptureOriginId, x.Purpose, x.ChecksumSha256, x.FileVersion)).ToHashSet();
                    var selected = photos.Where(x => x.Purpose != FieldPointEvidencePurpose.After).Select(x => (x.FileId, x.CaptureOriginId, x.Purpose, x.ChecksumSha256, x.FileVersion)).ToHashSet();
                    if (!pinned.SetEquals(selected)) Deny(409, "point_started_evidence_immutable");
                    missing = FieldPointEvidenceRules.MissingForReview(PhotoContext(point), PhotoFacts(point, photos));
                    if (missing.Length != 0) Deny(409, "point_evidence_incomplete");
                    point.Submit(id, actor); kind = "SUBMISSION"; break;
                }
            case "review" when command.Input is FieldPointReviewInput input:
                {
                    if (point.State != "PENDING_REVIEW" || point.LatestSubmissionId != input.SubmissionId ||
                        input.Decision is not ("ACCEPT" or "REQUEST_SUPPLEMENT" or "REJECT") || !HasText(input.Reason, 1000)) Deny(409, "invalid_state_transition");
                    if (input.Decision != "ACCEPT" && input.OfflineAcceptance is not null) Deny(400, "validation_error");
                    if (input.Decision == "REQUEST_SUPPLEMENT") { point.RequestSupplement(actor, role, input.SubmissionId); kind = "SUPPLEMENT_REQUIRED"; }
                    else if (input.Decision == "REJECT") { point.RejectResult(actor, role, input.SubmissionId); kind = "RESULT_REJECTED"; }
                    else
                    {
                        await PointReviewReadyAsync(point, source, ct);
                        await PointOfflineAcceptanceAsync(point, input.OfflineAcceptance, input.Reason, ct);
                        db.Entry(point).Property(x => x.State).IsModified = true; kind = "REVIEWED";
                    }
                    break;
                }
            case "incident" when command.Input is FieldPointIncidentInput input:
                {
                    if (point.StartOriginId != input.StartOriginId || point.State is not ("IN_PROGRESS" or "FINISHED" or "PENDING_REVIEW" or "SUPPLEMENT_REQUIRED"))
                        Deny(409, "point_dependency_mismatch");
                    if (!HasText(input.Reason, 1000) || input.Photos is null || input.Photos.Length > 5 ||
                        input.Photos.Any(x => x is null || x.Purpose != "AFTER")) Deny(400, "validation_error");
                    await CrewParentAsync(actor, project, point.ParentTaskId, point.ParentAssignmentId, ct);
                    photos = await PointPhotosAsync(point, id, input.Photos, ct);
                    point.ReportIncident(actor); kind = "INCIDENT"; break;
                }
            case "stop" when command.Input is FieldPointStopInput input:
                {
                    if (point.StartOriginId != input.StartOriginId || point.State is not ("IN_PROGRESS" or "FINISHED" or "PENDING_REVIEW" or "SUPPLEMENT_REQUIRED"))
                        Deny(409, "point_dependency_mismatch");
                    if (!HasText(input.Reason, 1000)) Deny(400, "validation_error");
                    point.StopByProjectManager(actor, role); kind = "STOP_ORDER"; break;
                }
            case "dispose" when command.Input is FieldPointDispositionInput input:
                {
                    if (point.State != "INCIDENT_REVIEW") Deny(409, "invalid_state_transition");
                    if (!HasText(input.Reason, 1000) || input.Disposition is not ("NORMAL_REQUIRED" or "SOURCE_REJECTED"))
                        Deny(400, "validation_error");
                    if (input.SourceVersion != Version(source.RowVersion)) Deny(409, "concurrency_conflict");
                    var incident = await db.Set<FieldRepairPointEntry>().AsNoTracking().SingleOrDefaultAsync(x =>
                        x.Id == input.IncidentId && x.PointId == pointId && x.ProjectId == project &&
                        (x.Kind == "INCIDENT" || x.Kind == "RESULT_REJECTED" || x.Kind == "STOP_ORDER"), ct);
                    if (incident is null) Deny(409, "point_incident_required");
                    if (input.Disposition == "SOURCE_REJECTED")
                    {
                        if (source.State != "REJECT" || source.DefectId is not null) Deny(409, "point_source_decision_required");
                    }
                    else
                    {
                        if (source.State is not ("KEEP_NEW" or "LINK_EXISTING") || source.DefectId is null ||
                            !await db.Defects.AnyAsync(x => x.Id == source.DefectId && x.ProjectId == project &&
                                x.Status != DefectStatus.Rejected && x.Status != DefectStatus.Unknown, ct))
                            Deny(409, "point_source_decision_required");
                    }
                    point.ResolveIncident(actor, role, input.Disposition); kind = "DISPOSITION"; break;
                }
            case "confirm" when command.Input is FieldPointFinalInput input:
                {
                    if (point.State != "PENDING_REVIEW" || !HasText(input.Reason, 1000)) Deny(409, "invalid_state_transition");
                    var review = await db.Set<FieldRepairPointEntry>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.ReviewId &&
                        x.PointId == pointId && x.ProjectId == project && x.Kind == "REVIEWED", ct);
                    if (review is null) Deny(409, "point_review_required");
                    var accepted = JsonSerializer.Deserialize<FieldPointReviewInput>(review.PayloadJson, Json)!;
                    if (accepted.SubmissionId != point.LatestSubmissionId || accepted.Decision != "ACCEPT") Deny(409, "point_review_not_current");
                    var reviewReceipt = await db.Set<FieldRepairPointReceipt>().AsNoTracking().SingleAsync(x => x.EntryId == review.Id, ct);
                    var reviewedVersion = JsonSerializer.Deserialize<Mutation>(reviewReceipt.OutcomeJson, Json)!.Version;
                    if (reviewedVersion != Version(point.RowVersion)) Deny(409, "point_review_not_current");
                    await PointReviewReadyAsync(point, source, ct);
                    await PointOfflineAcceptanceAsync(point, accepted.OfflineAcceptance, accepted.Reason, ct);
                    point.Confirm(actor, role, point.LatestSubmissionId!.Value, source.DefectId!.Value, now); kind = "CONFIRMED"; break;
                }
            default: Deny(400, "validation_error"); return null!;
        }
        var entry = FieldRepairPointEntry.Create(id, point, command.OriginId, actor, kind,
            JsonSerializer.Serialize(command.Input, Json), hash, now);
        db.Add(entry); db.Set<FieldRepairPointEvidence>().AddRange(photos);
        if (kind is "SUBMISSION" or "SUPPLEMENT_REQUIRED" or "CONFIRMED" or "INCIDENT" or "STOP_ORDER" or "RESULT_REJECTED" or "DISPOSITION")
        {
            var messageType = kind switch { "SUBMISSION" => "field.point.submitted.v1", "SUPPLEMENT_REQUIRED" => "field.point.supplement_requested.v1", "INCIDENT" => "field.point.incident.v1", "STOP_ORDER" => "field.point.stopped.v1", "RESULT_REJECTED" => "field.point.result_rejected.v1", "DISPOSITION" => "field.point.disposition.v1", _ => "field.point.confirmed.v1" };
            var eventKind = kind switch { "SUBMISSION" => "SUBMITTED", "SUPPLEMENT_REQUIRED" => "SUPPLEMENT", "INCIDENT" => "INCIDENT", "STOP_ORDER" => "STOPPED", "RESULT_REJECTED" => "RESULT_REJECTED", "DISPOSITION" => "DISPOSITION", _ => "CONFIRMED" };
            db.OutboxMessages.Add(OutboxMessage.Create(id, messageType, now, null,
                JsonSerializer.Serialize(new H6StoredEvent(1, id, eventKind, project, "FieldRepairPoint", pointId, id,
                    now, id, kind is "SUPPLEMENT_REQUIRED" or "RESULT_REJECTED" or "DISPOSITION" or "STOP_ORDER" ? point.CrewId : null), Json)));
        }
        // Entries must exist before the point's composite assessment/submission reference is written.
        db.ChangeTracker.DetectChanges();
        var tracked = db.Entry(point);
        var pending = tracked.CurrentValues.Clone();
        var original = tracked.OriginalValues.Clone();
        var modified = tracked.Properties.Where(x => x.IsModified).Select(x => x.Metadata.Name).ToArray();
        tracked.State = EntityState.Unchanged;
        await db.SaveChangesAsync(ct);
        tracked.CurrentValues.SetValues(pending);
        tracked.OriginalValues.SetValues(original);
        foreach (var property in modified) tracked.Property(property).IsModified = true;
        Audit(transport?.CallerId ?? actor, now, "field_point_" + command.Action, "FieldRepairPoint", point.Id, "Point " + kind,
            new { entry.Id, point.State, point.LatestAssessmentId, point.LatestSubmissionId, point.StartOriginId, point.FinishOriginId });
        await db.SaveChangesAsync(ct);
        var outcome = Outcome(id, 201, Version(point.RowVersion), new FieldPointActionView(id, await PointViewAsync(point, source, ct), missing));
        db.Add(FieldRepairPointReceipt.Create(id, JsonSerializer.Serialize(outcome, Json)));
        await db.SaveChangesAsync(ct);
        return outcome;
    }


    private async Task<(FieldRepairPointEntry Entry, FieldPointAssessmentInput Input)> PointAssessmentAsync(FieldRepairPoint point, CancellationToken token)
    {
        var entry = await db.Set<FieldRepairPointEntry>().AsNoTracking().SingleAsync(x => x.Id == point.LatestAssessmentId &&
            x.PointId == point.Id && x.ProjectId == point.ProjectId && x.Kind == "ASSESSMENT", token);
        return (entry, JsonSerializer.Deserialize<FieldPointAssessmentInput>(entry.PayloadJson, Json)!);
    }
    private async Task<FieldRepairPointEvidence[]> RecheckPointPhotosAsync(FieldRepairPoint point, Guid entry, Guid previous, CancellationToken token)
    {
        var rows = await db.Set<FieldRepairPointEvidence>().AsNoTracking().Where(x => x.EntryId == previous && x.PointId == point.Id).ToArrayAsync(token);
        return await PointPhotosAsync(point, entry, PhotoInputs(rows), token);
    }
    private async Task<string[]> PointAdmissionAsync(FieldRepairPoint point, FieldDiscovery source, FieldInspectionTask parent,
        FieldDiscoverySubmitInput input, FieldRepairPointEvidence[] photos, DateTimeOffset now, CancellationToken token)
    {
        var reasons = FieldPointEvidenceRules.MissingForStart(PhotoContext(point), PhotoFacts(point, photos)).ToList();
        var admission = await EvaluateAsync(source, parent, input, photos.Any(x => x.Purpose == FieldPointEvidencePurpose.Before), now, token);
        reasons.AddRange(admission.Missing);
        if (!await HasPointCapabilityAsync(point, input.GrantId, token)) reasons.Add("POINT_MEASURE_ONLY");
        if (source.State == "REJECT") reasons.Add("POINT_SOURCE_REJECTED");
        if (admission.Grant is { } grant)
        {
            var window = await FieldPointWindowResolver.ResolveAsync(db, source, grant, token);
            if (window.MissingReason is { } reason) reasons.Add(reason);
            else if (!window.Window!.Allows(now)) reasons.Add("POINT_ORIGINAL_WINDOW_NOT_ACTIVE");
        }
        if (admission.Scope is { } scope && input.Scope is { } scopeInput)
        {
            var started = await (from other in Points.AsNoTracking()
                                 join assessment in db.Set<FieldRepairPointEntry>().AsNoTracking() on other.LatestAssessmentId equals (Guid?)assessment.Id
                                 where other.ProjectId == point.ProjectId && other.Id != point.Id && other.StartOriginId != null &&
                                     other.State != "NORMAL_REQUIRED" && other.State != "SOURCE_REJECTED"
                                 select assessment.PayloadJson).ToArrayAsync(token);
            foreach (var json in started)
            {
                var other = JsonSerializer.Deserialize<FieldPointAssessmentInput>(json, Json)!;
                if (other.Source.Scope is not { } otherScope || otherScope.PhysicalRoadId != scopeInput.PhysicalRoadId) continue;
                if (otherScope.RouteVersionId != scopeInput.RouteVersionId || otherScope.SegmentSetId != scopeInput.SegmentSetId ||
                    otherScope.LayoutRevisionId != scopeInput.LayoutRevisionId || otherScope.SlabId != scopeInput.SlabId ||
                    !(otherScope.ToMeters <= scopeInput.FromMeters || otherScope.FromMeters >= scopeInput.ToMeters ||
                      otherScope.OffsetToMeters <= scopeInput.OffsetFromMeters || otherScope.OffsetFromMeters >= scopeInput.OffsetToMeters))
                    reasons.Add("POINT_REPAIR_SCOPE_CONFLICT");
            }
        }
        return reasons.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }
    private async Task PointReviewReadyAsync(FieldRepairPoint point, FieldDiscovery source, CancellationToken token)
    {
        if (source.State is not ("KEEP_NEW" or "LINK_EXISTING") || source.DefectId is null ||
            !await db.Defects.AnyAsync(x => x.Id == source.DefectId && x.ProjectId == point.ProjectId &&
                x.Status != DefectStatus.Rejected && x.Status != DefectStatus.Unknown, token)) Deny(409, "point_source_verification_required");
        var assessment = await PointAssessmentAsync(point, token);
        if (!await db.Defects.AnyAsync(x => x.Id == source.DefectId && x.ProjectId == point.ProjectId &&
            x.DefectTypeCode == assessment.Input.Source.DefectTypeCode &&
            x.RoadSectionVersionId == assessment.Input.Source.Scope!.RouteVersionId, token)) Deny(409, "point_confirmed_source_scope_mismatch");
        if (point.FinishedAt is null || point.StartedAt is null || point.OriginalWindowExpiresAt is null ||
            point.FinishedAt >= point.OriginalWindowExpiresAt &&
                (await PointExecutionBindingAsync(point, point.StartOriginId, "POINT_START", token) is null ||
                 await PointExecutionBindingAsync(point, point.FinishOriginId, "POINT_FINISH", token) is null))
            Deny(409, "point_finish_outside_original_window");
        var files = await RecheckPointPhotosAsync(point, Guid.NewGuid(), point.LatestSubmissionId!.Value, token);
        if (FieldPointEvidenceRules.MissingForReview(PhotoContext(point), PhotoFacts(point, files)).Length != 0) Deny(409, "point_evidence_incomplete");
    }
}
