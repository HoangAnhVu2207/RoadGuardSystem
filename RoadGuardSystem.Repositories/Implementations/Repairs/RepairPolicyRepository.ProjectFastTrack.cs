using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairPolicyRepository
{
    public async Task<ProjectFastTrackPolicyResult> ExecuteProjectPolicyAsync(ProjectFastTrackPolicyCommand command,
        CancellationToken cancellationToken)
    {
        var token = cancellationToken;
        var read = command.Action is ProjectFastTrackPolicyAction.Current or ProjectFastTrackPolicyAction.ReadDraft
            or ProjectFastTrackPolicyAction.ReadRevision;
        try
        {
            if (read)
            {
                return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                    await GuardProjectPolicyAsync(command, readOnly: true, token);
                    var result = await ReadProjectPolicyAsync(command, token);
                    await tx.CommitAsync(token);
                    return result;
                });
            }

            var operation = command.Action == ProjectFastTrackPolicyAction.CreateDraft
                ? "rc4.b1.fast-track.draft" : "rc4.b1.fast-track.publish";
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command, Json)))
                .ToLowerInvariant();
            Task Guard(CancellationToken ct) => GuardProjectPolicyAsync(command, readOnly: false, ct);

            // A concurrent same-key command can be committed between the service's preflight
            // lookup and acquisition of the project lock. Exit the transaction and replay it.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var receipt = await receipts.ExecuteSerializableAsync(command.ActorId, command.ProjectId, operation,
                        command.Key!, fingerprint, async ct =>
                        {
                            await Guard(ct);
                            if (await db.IdempotencyRecords.AnyAsync(row => row.ActorUserId == command.ActorId &&
                                    row.ProjectId == command.ProjectId && row.Operation == operation &&
                                    row.IdempotencyKey == command.Key, ct))
                                throw new AlreadyCommitted();

                            await CheckPolicyWriteAsync(command, ct);
                            var now = clock.GetUtcNow();
                            if (command.Action == ProjectFastTrackPolicyAction.CreateDraft)
                            {
                                var result = await CreateProjectDraftAsync(command, now, ct);
                                return (result.DraftId, JsonSerializer.Serialize(result, Json));
                            }
                            var publication = await PublishProjectPolicyAsync(command, now, ct);
                            return (publication.RevisionId, JsonSerializer.Serialize(publication, Json));
                        }, token, receiptAccessGuard: Guard);
                    if (receipt.Status == IdempotencyOperationStatus.Conflict) return new(409, "idempotency_conflict");
                    if (command.Action == ProjectFastTrackPolicyAction.CreateDraft)
                    {
                        var draft = JsonSerializer.Deserialize<ProjectFastTrackPolicyDraftCreated>(receipt.OutcomeJson, Json)!;
                        return new(201, Value: draft, Version: draft.Version);
                    }
                    var published = JsonSerializer.Deserialize<ProjectFastTrackPolicyPublished>(receipt.OutcomeJson, Json)!;
                    return new(201, Value: published, Version: published.Version);
                }
                catch (AlreadyCommitted) when (attempt == 0) { db.ChangeTracker.Clear(); }
            }
        }
        catch (ProjectPolicyRejection exception)
        {
            db.ChangeTracker.Clear();
            return new(exception.Status, exception.Code);
        }
    }

    private async Task GuardProjectPolicyAsync(ProjectFastTrackPolicyCommand command, bool readOnly, CancellationToken token)
    {
        var canReadRevision = command.Action == ProjectFastTrackPolicyAction.ReadRevision && command.Role == UserRoleCode.Supervisor;
        if (command.Role != UserRoleCode.ProjectManager && !canReadRevision) throw new ProjectPolicyRejection(403, "access_forbidden");
        await Anh02ReceiptAuthority.LockAsync(db, command.ActorId, command.ProjectId, token, readOnly);
        if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(command.ActorId, command.Role, token))
            throw new ProjectPolicyRejection(403, "access_forbidden");
        // Supervisor has global read scope in ProjectScopeGuard. PM needs current project membership.
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (!canReadRevision && !await db.ProjectMembers.AnyAsync(row => row.ProjectId == command.ProjectId &&
            row.UserId == command.ActorId && row.RoleCode == command.Role && row.Status == ProjectMemberStatus.Active &&
            row.ValidFrom <= day && (row.ValidTo == null || row.ValidTo >= day), token))
            throw new ProjectPolicyRejection(403, "access_forbidden");

        if (!await db.Projects.AnyAsync(row => row.Id == command.ProjectId, token))
            throw new ProjectPolicyRejection(404, "not_found");
        if (!await ProjectFastTrackPolicySql.HasSchemaAsync(db, token))
            throw new ProjectPolicyRejection(503, "service_unavailable");

        // Scoped existence applies to publication replays as well as first attempts.
        if (command.Action == ProjectFastTrackPolicyAction.Publish &&
            await ProjectFastTrackPolicySql.DraftAsync(db, command.ProjectId, command.ResourceId!.Value, token) is null)
            throw new ProjectPolicyRejection(404, "not_found");
    }

    private async Task CheckPolicyWriteAsync(ProjectFastTrackPolicyCommand command, CancellationToken token)
    {
        if (!await db.Projects.AnyAsync(row => row.Id == command.ProjectId && row.Status == ProjectStatus.Active, token))
            throw new ProjectPolicyRejection(409, "project_not_active");
    }

    private async Task<ProjectFastTrackPolicyResult> ReadProjectPolicyAsync(ProjectFastTrackPolicyCommand command,
        CancellationToken token)
    {
        switch (command.Action)
        {
            case ProjectFastTrackPolicyAction.ReadDraft:
                var draft = await ProjectFastTrackPolicySql.DraftAsync(db, command.ProjectId, command.ResourceId!.Value, token)
                    ?? throw new ProjectPolicyRejection(404, "not_found");
                var definition = ProjectFastTrackPolicySql.Decode<ProjectFastTrackPolicyDefinition>(draft.Definition);
                var draftTag = Convert.ToBase64String(draft.Version);
                return new(200, Value: new ProjectFastTrackPolicyDraft(draft.Id, draft.BaseRevisionId, definition.Rules,
                    definition.Methods, draftTag, definition.ValidUntil), Version: draftTag);

            case ProjectFastTrackPolicyAction.ReadRevision:
                var revision = await ProjectFastTrackPolicySql.RevisionAsync(db, command.ProjectId, command.ResourceId!.Value, token)
                    ?? throw new ProjectPolicyRejection(404, "not_found");
                return new(200, Value: await ProjectFastTrackPolicySql.ViewAsync(db, revision, token));

            default:
                var state = await ProjectFastTrackPolicySql.StateAsync(db, command.ProjectId, clock.GetUtcNow(), token);
                var latest = await ProjectFastTrackPolicySql.LatestDraftAsync(db, command.ProjectId, state.HeadId, token);
                var representation = new { state.HeadId, LatestDraftId = latest, Held = false, state.Missing, Ready = state.Policy is not null };
                var version = Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(representation, Json)));
                return new(200, Value: new ProjectFastTrackPolicyCurrent(command.ProjectId, state.Policy is not null, state.Missing,
                    state.Policy, version, latest, state.HeadId, false, null), Version: version);
        }
    }

    private async Task<ProjectFastTrackPolicyDraftCreated> CreateProjectDraftAsync(ProjectFastTrackPolicyCommand command,
        DateTimeOffset now, CancellationToken token)
    {
        var definition = command.Draft!;
        var error = ProjectFastTrackPolicyRules.ValidateDraft(definition);
        if (error is not null || definition.ValidUntil <= now) throw new ProjectPolicyRejection(422, error ?? "invalid_policy");
        var head = await ProjectFastTrackPolicySql.HeadAsync(db, command.ProjectId, token);
        if (head?.Id != definition.BaseRevisionId) throw new ProjectPolicyRejection(409, "stale_policy");

        var id = Guid.NewGuid();
        var tag = await ProjectFastTrackPolicySql.InsertDraftAsync(db, command.ProjectId, id, command.ActorId,
            definition, now, token);
        return new(id, tag, []);
    }

    private async Task<ProjectFastTrackPolicyPublished> PublishProjectPolicyAsync(ProjectFastTrackPolicyCommand command,
        DateTimeOffset now, CancellationToken token)
    {
        var draft = (await ProjectFastTrackPolicySql.DraftAsync(db, command.ProjectId, command.ResourceId!.Value, token))!;
        if (!string.Equals(Convert.ToBase64String(draft.Version), command.IfMatch, StringComparison.Ordinal))
            throw new ProjectPolicyRejection(412, "concurrency_conflict");
        var input = command.Publication!;
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000)
            throw new ProjectPolicyRejection(422, "invalid_policy");

        var head = await ProjectFastTrackPolicySql.HeadAsync(db, command.ProjectId, token);
        if (draft.BaseRevisionId != input.BaseRevisionId || draft.BaseRevisionId != head?.Id)
            throw new ProjectPolicyRejection(409, "stale_policy");
        var definition = ProjectFastTrackPolicySql.Decode<ProjectFastTrackPolicyDefinition>(draft.Definition);
        var active = await ProjectFastTrackPolicySql.ActiveCodesAsync(db, token);
        var error = ProjectFastTrackPolicyRules.ValidateForPublication(definition, active);
        if (error is "catalog_mismatch" or "policy_incomplete") throw new ProjectPolicyRejection(409, error);
        if (error is not null || definition.ValidUntil <= now) throw new ProjectPolicyRejection(422, error ?? "invalid_policy");

        var revisionId = Guid.NewGuid();
        var revisionNo = checked((head?.RevisionNo ?? 0) + 1);
        var version = await ProjectFastTrackPolicySql.InsertRevisionAsync(db, command.ProjectId, revisionId, draft.Id,
            command.ActorId, revisionNo, definition, now, head is not null, token);
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, now, "project_fast_track_policy_publish",
            "ProjectFastTrackPolicyRevision", revisionId, null, null, input.Reason, "rc4.b1", revisionId));
        await db.SaveChangesAsync(token);
        return new(revisionId, revisionNo, now, version);
    }

    private sealed class ProjectPolicyRejection(int status, string code) : Exception(code)
    {
        public int Status { get; } = status;
        public string Code { get; } = code;
    }
}

