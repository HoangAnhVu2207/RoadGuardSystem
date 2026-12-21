using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    // This command publishes a source for review; it never creates a Defect, repair or Crew child task.
    public Task<RepairWorkflowResult> SubmitPointSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldDiscoverySubmitInput input, string key, string sourceVersion, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.RepairCrew, project, "point.source", key,
            new { point, input, sourceVersion }, async ct =>
            {
                await GuardObservationAsync(actor, role, project, point, ct);
                if (!await Points.AnyAsync(x => x.Id == point && x.ProjectId == project, ct)) Deny(404, "not_found");
            }, ct => SubmitPointSourceCoreAsync(actor, project, point, input, sourceVersion, ct), token);

    private async Task<Mutation> SubmitPointSourceCoreAsync(Guid actor, Guid project, Guid point,
        FieldDiscoverySubmitInput input, string sourceVersion, CancellationToken ct, PointTransport? transport = null)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Point writes require the caller transaction.");
        if (transport is null) await GuardPointOnlineOriginAsync(project, input.OriginId, ct);
        var hash = transport?.CoreHash ?? RoadCoverageResolver.Hash(new { kind = "POINT_SOURCE_SUBMISSION", actor, point, input });
        if (await OriginAsync(project, input.OriginId, hash, ct) is { } original) return original;
        var source = (await FindAsync(project, point, true, ct))!;
        RequireVersion(sourceVersion, source.RowVersion);
        if (source.State is not ("DRAFT" or "SUPPLEMENT_REQUIRED")) Deny(409, "invalid_state_transition");
        var (parent, assignment) = await CrewParentAsync(actor, project, source.ParentTaskId, source.ParentAssignmentId, ct);
        if (!CanReport(parent.Status)) Deny(409, "invalid_state_transition");
        var now = clock.GetUtcNow();
        ValidateSubmission(input, now);
        if (input.ObservedAt < assignment.AssignedAt || input.ObservedAt > now) Deny(400, "field_observed_at_invalid");
        if (!await db.DefectTypes.AnyAsync(x => x.Code == input.DefectTypeCode && x.IsActive, ct)) Deny(400, "defect_type_invalid");
        var id = transport?.EffectId ?? Guid.NewGuid();
        var evidence = await VerifiedEvidenceAsync(source, id, input.Evidence ?? [], ct);
        var admission = await EvaluateAsync(source, parent, input, evidence.Length > 0, now, ct);
        var missing = admission.Missing.ToList();
        // Source publication is allowed when repair is blocked. These reasons never authorize a START.
        missing.Add("POINT_EXECUTION_ASSESSMENT_REQUIRED");
        var currentPoint = await Points.SingleAsync(x => x.Id == point && x.ProjectId == project, ct);
        if (!await HasPointCapabilityAsync(currentPoint, input.GrantId, ct)) missing.Add("POINT_MEASURE_ONLY");
        if (admission.Grant is { } grant)
        {
            var window = await FieldPointWindowResolver.ResolveAsync(db, source, grant, ct);
            if (window.MissingReason is { } reason) missing.Add(reason);
            else if (!window.Window!.Allows(now)) missing.Add("POINT_ORIGINAL_WINDOW_NOT_ACTIVE");
        }
        var entry = new FieldDiscoveryEntry(id, project, point, actor, input.OriginId, "SUBMISSION",
            JsonSerializer.Serialize(input, Json), hash, JsonSerializer.Serialize(missing.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), Json), now);
        Entries.Add(entry); db.Set<FieldDiscoveryEvidence>().AddRange(evidence);
        source.RecordSubmission(id, canOpenFastTrack: false);
        // The point representation includes source state/version, so its strong ETag must change too.
        await TouchSourcePointAsync(project, point, ct);
        db.OutboxMessages.Add(OutboxMessage.Create(id, "field.observation.submitted.v1", now, null,
            JsonSerializer.Serialize(new H6StoredEvent(1, id, "SUBMITTED", project, "FieldObservation",
                point, id, now, id), Json)));
        Audit(transport?.CallerId ?? actor, now, "field_point_source_submitted", "FieldDiscovery", point, "Publish a point source without admitting repair",
            new { entry.Id, source.State, Missing = missing });
        await db.SaveChangesAsync(ct);
        return await SaveOutcomeAsync(source, entry, ct);
    }

    private async Task TouchSourcePointAsync(Guid project, Guid observation, CancellationToken token)
    {
        var point = await Points.SingleOrDefaultAsync(x => x.ProjectId == project && x.Id == observation, token);
        if (point is not null) db.Entry(point).Property(x => x.State).IsModified = true;
        var policyPoint = await PolicyPoints.SingleOrDefaultAsync(x => x.ProjectId == project && x.Id == observation, token);
        if (policyPoint is not null)
        {
            if (policyPoint.State is "CONFIRMED" or "NORMAL_REQUIRED" or "SOURCE_REJECTED") Deny(409, "point_source_immutable");
            db.Entry(policyPoint).Property(x => x.State).IsModified = true;
        }
    }
}
