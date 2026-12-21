using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private Task QueueSourceReviewedAsync(FieldDiscovery source, FieldDiscoveryEntry entry, string kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        db.OutboxMessages.Add(RoadGuardSystem.BusinessObjects.Messaging.OutboxMessage.Create(entry.Id,
            "field.observation.reviewed.v1", entry.RecordedAt, null, JsonSerializer.Serialize(
                new RoadGuardSystem.Repositories.Messaging.H6StoredEvent(1, entry.Id, kind, source.ProjectId,
                    "FieldObservation", source.Id, entry.Id, entry.RecordedAt, entry.Id, source.CrewId), Json)));
        return Task.CompletedTask;
    }

    public Task<RepairWorkflowResult> CorrectPointSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        FieldPointSourceCorrectionInput input, string key, string pointVersion, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.ProjectManager, project, "point.source-correction", key,
            new { pointId, input, pointVersion }, ct => GuardObservationAsync(actor, role, project, pointId, ct), async ct =>
            {
                await GuardPointOnlineOriginAsync(project, input.OriginId, ct);
                var hash = RoadCoverageResolver.Hash(new { pointId, actor, input });
                if (await OriginAsync(project, input.OriginId, hash, ct) is { } previousOutcome) return previousOutcome;
                var source = (await FindAsync(project, pointId, true, ct))!;
                var point = await Points.FromSqlInterpolated($"SELECT * FROM [FieldRepairPoints] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={pointId}")
                    .SingleOrDefaultAsync(x => x.ProjectId == project, ct);
                var policyPoint = point is null ? await PolicyPoints.FromSqlInterpolated(
                    $"SELECT * FROM [FieldPolicyPointExecutions] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={pointId}")
                    .SingleOrDefaultAsync(x => x.ProjectId == project, ct) : null;
                if (point is null && policyPoint is null) Deny(404, "not_found");
                var pointState = point?.State ?? policyPoint!.State;
                var startOrigin = point?.StartOriginId ?? policyPoint?.StartOriginId;
                RequireVersion(pointVersion, point?.RowVersion ?? policyPoint!.RowVersion); RequireVersion(input.SourceVersion, source.RowVersion);
                if (!await db.Projects.AnyAsync(x => x.Id == project && x.Status == ProjectStatus.Active, ct))
                    Deny(409, "project_not_active");
                if (input.SupersedesDecisionId == Guid.Empty || !HasText(input.Reason, 1000) ||
                    input.Action is not ("UNLINK" or "RELINK" or "REJECT") ||
                    (input.Action == "RELINK" ? input.DefectId is null || input.DefectId == Guid.Empty : input.DefectId is not null || input.DefectVersion is not null))
                    Deny(400, "validation_error");
                if (pointState == "CONFIRMED") Deny(409, "point_confirmed_source_immutable");
                if (startOrigin is not null && pointState != "INCIDENT_REVIEW") Deny(409, "point_source_stop_required");
                if (source.State is not ("KEEP_NEW" or "LINK_EXISTING") || source.DefectId is null || source.RepairItemId is not null)
                    Deny(409, "invalid_state_transition");
                var superseded = await Entries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.SupersedesDecisionId &&
                    x.ProjectId == project && x.ObservationId == pointId && (x.Kind == "DECISION" || x.Kind == "CORRECTION"), ct);
                if (superseded is null || superseded.OutcomeJson is null) Deny(409, "source_decision_not_current");
                var prior = JsonSerializer.Deserialize<Mutation>(superseded.OutcomeJson, Json)!;
                if (prior.Version != Version(source.RowVersion)) Deny(409, "source_decision_not_current");
                if (input.Action == "RELINK")
                {
                    var target = await db.Defects.FromSqlInterpolated($"SELECT * FROM [Defects] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={input.DefectId}")
                        .AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == project, ct);
                    if (target is null) Deny(404, "not_found");
                    if (string.IsNullOrWhiteSpace(input.DefectVersion)) Deny(428, "target_version_required");
                    var version = await db.Defects.Where(x => x.Id == target.Id).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync(ct);
                    if (input.DefectVersion != Version(version)) Deny(409, "concurrency_conflict");
                    if (target.Status is DefectStatus.Unknown or DefectStatus.Rejected) Deny(409, "defect_not_linkable");
                    if (target.Id == source.DefectId) Deny(409, "source_link_unchanged");
                }
                var before = new { source.State, source.DefectId };
                source.CorrectAcceptedSource(input.Action, input.DefectId);
                var now = clock.GetUtcNow();
                var entry = new FieldDiscoveryEntry(Guid.NewGuid(), project, pointId, actor, input.OriginId, "CORRECTION",
                    JsonSerializer.Serialize(new { input, previous = before, state = source.State, defectId = source.DefectId }, Json), hash, "[]", now);
                Entries.Add(entry); await TouchSourcePointAsync(project, pointId, ct);
                Audit(actor, now, "field_observation_corrected", "FieldDiscovery", pointId, input.Reason.Trim(),
                    new { entry.Id, input.SupersedesDecisionId, previous = before, source.State, source.DefectId });
                await QueueSourceReviewedAsync(source, entry, "CORRECTED", ct);
                await db.SaveChangesAsync(ct);
                return await SaveOutcomeAsync(source, entry, ct);
            }, token);
}
