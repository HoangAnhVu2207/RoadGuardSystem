using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairLateClaimRepository(RoadGuardDbContext db, IdempotencyOperationService receipts,
    RepairWorkflowRepository repairs, TimeProvider clock) : IRepairLateClaimRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] States = ["DRAFT", "PENDING_PM", "SUPPLEMENT_REQUIRED", "ACCEPTED_RESULT_ONLY", "REJECTED"];
    private DbSet<RepairLateClaim> Claims => db.Set<RepairLateClaim>();
    private DbSet<RepairLateClaimEntry> Entries => db.Set<RepairLateClaimEntry>();
    private sealed record Mutation(Guid Id, string Version, JsonElement Value);
    private sealed record Facts(RepairLateClaimSourceView Source, RepairLateClaimEvidenceView[] Evidence, string[] MissingReasons);
    private sealed class Denied(int status, string code) : Exception
    { public RepairWorkflowResult Result { get; } = new(status, code); }
    private sealed class ExistingReceipt : Exception;
    [DoesNotReturn] private static void Deny(int status, string code) => throw new Denied(status, code);
    private static string Version(RepairLateClaim claim) => Convert.ToBase64String(claim.RowVersion);
    private static void Text(string? value)
    { if (string.IsNullOrWhiteSpace(value) || value.Length > 2000) Deny(400, "validation_error"); }

    private async Task<RepairFieldTaskBinding> Guard(RepairLateClaimScope scope, bool current, CancellationToken ct)
    {
        if (scope.Role is not (UserRoleCode.RepairCrew or UserRoleCode.ProjectManager)) Deny(403, "access_forbidden");
        var result = await repairs.GuardLateClaimAsync(scope, current, ct);
        if (result.Status >= 400) Deny(result.Status, result.Code!);
        return (RepairFieldTaskBinding)result.Value!;
    }

    private Task<RepairLateClaim?> Find(RepairLateClaimScope scope, Guid id, CancellationToken ct)
        => Claims.FromSqlInterpolated($"SELECT * FROM [RepairLateClaims] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={id}")
            .SingleOrDefaultAsync(x => x.ProjectId == scope.ProjectId && x.PackageId == scope.PackageId &&
                x.ItemId == scope.ItemId && x.TaskId == scope.TaskId, ct);

    private async Task<RepairWorkflowResult> Write(RepairLateClaimScope scope, UserRoleCode required, string action,
        Guid? claim, string key, object body, Func<RepairFieldTaskBinding, CancellationToken, Task<RepairLateClaim>> write, CancellationToken token)
    {
        var operation = "repair.late-claim." + action + ".v1";
        var fingerprint = RoadCoverageResolver.Hash(new { scope.ProjectId, scope.PackageId, scope.ItemId, scope.TaskId, claim, body });
        async Task Check(CancellationToken ct)
        {
            if (scope.Role != required) Deny(403, "access_forbidden");
            await Guard(scope, true, ct);
            if (claim is { } id && await Find(scope, id, ct) is null) Deny(404, "not_found");
        }
        while (true)
        {
            try
            {
                var result = await receipts.ExecuteSerializableAsync(scope.ActorId, scope.ProjectId, operation, key, fingerprint, async ct =>
                {
                    await Check(ct);
                    if (await db.IdempotencyRecords.AsNoTracking().AnyAsync(x => x.ActorUserId == scope.ActorId &&
                        x.ProjectId == scope.ProjectId && x.Operation == operation && x.IdempotencyKey == key, ct)) throw new ExistingReceipt();
                    var binding = await Guard(scope, true, ct);
                    var head = await write(binding, ct);
                    var outcome = new Mutation(head.Id, Version(head), JsonSerializer.SerializeToElement(await View(head, ct), Json));
                    return (head.Id, JsonSerializer.Serialize(outcome, Json));
                }, token, receiptAccessGuard: Check);
                if (result.Status == IdempotencyOperationStatus.Conflict) return new(409, "idempotency_key_reused");
                var saved = JsonSerializer.Deserialize<Mutation>(result.OutcomeJson, Json)!;
                var replay = result.Status == IdempotencyOperationStatus.Replayed;
                return new(replay ? 200 : 201, Value: saved.Value, Version: saved.Version, Replayed: replay);
            }
            catch (ExistingReceipt) { db.ChangeTracker.Clear(); }
            catch (Denied denied) { db.ChangeTracker.Clear(); return denied.Result; }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new(409, "concurrency_conflict"); }
            catch (RepairFieldCoreRejectedException rejected) { db.ChangeTracker.Clear(); return new(rejected.Status, rejected.Code); }
        }
    }

    public Task<RepairWorkflowResult> CreateAsync(RepairLateClaimScope scope, RepairLateClaimCreateInput input, string key, CancellationToken token)
        => Write(scope, UserRoleCode.RepairCrew, "create", null, key, input, async (binding, ct) =>
        {
            Text(input.Explanation);
            if (input.StartOriginId == Guid.Empty) Deny(400, "validation_error");
            var source = await Sources(binding, input.StartOriginId, null, ct);
            if (await Claims.AnyAsync(x => x.BindingId == binding.Id && x.StartOriginId == input.StartOriginId, ct))
                Deny(409, "late_claim_exists");
            if ((source.Authority is not null || source.Start.Binding.FirstServerReceivedAt < source.View.OriginalWindowEnd ||
                source.Start.Admission.AdmittedAt < source.View.OriginalWindowEnd) &&
                (await db.Set<OfflineDeviceRevocation>().AnyAsync(x => x.DeviceRegistrationId == source.Start.Device.Id, ct) ||
                 !await db.Set<RepairPolicyRevision>().AnyAsync(x => x.Id == binding.PolicyRevisionId && !x.Revocations.Any(), ct)))
                Deny(409, "late_claim_source_invalid");
            var row = new RepairLateClaim(Guid.NewGuid(), scope.ProjectId, scope.PackageId, scope.ItemId, binding.Id,
                scope.TaskId, binding.AssignmentId, binding.CrewId, input.StartOriginId, source.Start.Binding.Id,
                source.Start.Admission.BatchId, source.Start.Admission.Id, clock.GetUtcNow());
            Claims.Add(row);
            await db.SaveChangesAsync(ct);
            await Append(scope, row, "CREATED", input.Explanation, input,
                new(source.View, [], ["SIGNED_FINISH_REQUIRED", "VERIFIED_AFTER_REQUIRED", "COMPLETION_DECLARATION_REQUIRED"]), source, ct);
            return row;
        }, token);

    public Task<RepairWorkflowResult> SubmitAsync(RepairLateClaimScope scope, Guid claim, RepairLateClaimSubmitInput input,
        string key, string version, CancellationToken token)
        => Write(scope, UserRoleCode.RepairCrew, "submit", claim, key, new { input, version }, async (binding, ct) =>
        {
            Text(input.Explanation);
            var row = (await Find(scope, claim, ct))!;
            if (Version(row) != version) Deny(409, "concurrency_conflict");
            if (row.State is not ("DRAFT" or "SUPPLEMENT_REQUIRED")) Deny(409, "invalid_state_transition");
            var source = await Sources(binding, row.StartOriginId, input.FinishOriginId, ct);
            RequirePinnedSource(row, source);
            var facts = await FactsAsync(binding, source, input, ct);
            await Append(scope, row, "SUBMITTED", input.Explanation, input, facts, source, ct);
            return row;
        }, token);

    public Task<RepairWorkflowResult> DecideAsync(RepairLateClaimScope scope, Guid claim, RepairLateClaimDecisionInput input,
        string key, string version, CancellationToken token)
        => Write(scope, UserRoleCode.ProjectManager, "decide", claim, key, new { input, version }, async (binding, ct) =>
        {
            Text(input.Reason);
            if (input.Decision is not ("ACCEPT_RESULT" or "REQUEST_SUPPLEMENT" or "REJECT")) Deny(400, "validation_error");
            if (input.Decision == "ACCEPT_RESULT" && (!input.EvidenceReviewed || !input.OriginalTimeUnverifiedAcknowledged ||
                !input.NoRetroactiveAuthorityAcknowledged)) Deny(400, "validation_error");
            var row = (await Find(scope, claim, ct))!;
            if (Version(row) != version) Deny(409, "concurrency_conflict");
            if (row.State != "PENDING_PM") Deny(409, "invalid_state_transition");
            var submitted = await Entries.AsNoTracking().SingleAsync(x => x.Id == row.LatestSubmissionId && x.ClaimId == row.Id, ct);
            var declaration = JsonSerializer.Deserialize<RepairLateClaimSubmitInput>(submitted.PayloadJson, Json)!;
            var source = await Sources(binding, row.StartOriginId, declaration.FinishOriginId, ct);
            RequirePinnedSource(row, source);
            // Reject/supplement can disposition an incomplete declaration without asserting validity of its evidence.
            var facts = JsonSerializer.Deserialize<Facts>(submitted.SourceFactsJson, Json)!;
            if (input.Decision == "ACCEPT_RESULT")
            {
                var current = await FactsAsync(binding, source, declaration, ct);
                if (current.MissingReasons.Length != 0 || RoadCoverageResolver.Hash(facts) != RoadCoverageResolver.Hash(current))
                    Deny(409, "late_claim_sources_incomplete");
                facts = current;
            }
            await Append(scope, row, input.Decision, input.Reason, input, facts, source, ct);
            return row;
        }, token);

    private static void RequirePinnedSource(RepairLateClaim row, RepairLateClaimSource.Sources source)
    {
        if (row.SourceBindingId != source.Start.Binding.Id || row.SourceBatchId != source.Start.Admission.BatchId ||
            row.SourceAdmissionId != source.Start.Admission.Id) Deny(409, "late_claim_source_invalid");
    }

    private async Task<RepairLateClaimSource.Sources> Sources(RepairFieldTaskBinding binding, Guid start, Guid? finish, CancellationToken ct)
        => await RepairLateClaimSource.ReadAsync(db, binding, start, finish, ct) ?? throw new Denied(409, "late_claim_source_invalid");

    private async Task Append(RepairLateClaimScope scope, RepairLateClaim row, string kind, string reason, object input,
        Facts facts, RepairLateClaimSource.Sources source, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var id = Guid.NewGuid(); var previous = row.LatestEntryId;
        reason = reason.Trim();
        var payload = JsonSerializer.Serialize(input, Json); var sourceJson = JsonSerializer.Serialize(facts, Json);
        var hash = RoadCoverageResolver.Hash(new { row.Id, previous, kind, reason, payload, sourceJson, scope.ActorId, at = now });
        Entries.Add(new(id, row.Id, row.ProjectId, scope.ActorId, previous, kind, reason.Trim(), payload, sourceJson, hash, now,
            source.Finish?.Binding.Id, source.Finish?.Admission.BatchId, source.Finish?.Admission.Id));
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), scope.ActorId, now, "repair_late_claim_" + kind.ToLowerInvariant(),
            "RepairLateClaim", row.Id, JsonSerializer.Serialize(new { row.State, row.Revision, row.LatestEntryId }, Json),
            JsonSerializer.Serialize(new
            {
                entryId = id,
                kind,
                hash,
                originalTimeVerified = false,
                executionAuthorizationCreated = false,
                formalRepairResolved = false
            }, Json), reason.Trim(), "repair.late-claim", id, ["state", "revision", "latestEntryId", "entryId", "kind", "hash", "originalTimeVerified", "executionAuthorizationCreated", "formalRepairResolved"]));
        // The entry trigger advances the head in the same transaction. No transient fork can commit through the API.
        await db.SaveChangesAsync(ct);
        await db.Entry(row).ReloadAsync(ct);
    }

    private async Task<RepairLateClaimView> View(RepairLateClaim row, CancellationToken ct)
    {
        var history = await Entries.AsNoTracking().Where(x => x.ClaimId == row.Id).ToArrayAsync(ct);
        var ordered = new List<RepairLateClaimEntryView>(); Guid? previous = null;
        while (history.SingleOrDefault(x => x.PreviousEntryId == previous) is { } entry)
        {
            var facts = JsonSerializer.Deserialize<Facts>(entry.SourceFactsJson, Json)!;
            ordered.Add(new(entry.Id, entry.PreviousEntryId, entry.Kind, entry.ActorId, entry.Reason, entry.RecordedAt,
                entry.ContentHash, facts.Source, facts.Evidence, facts.MissingReasons));
            previous = entry.Id;
        }
        return new(row.Id, row.ProjectId, row.PackageId, row.ItemId, row.TaskId, row.CrewId, row.StartOriginId,
            row.State, row.Revision, row.LatestSubmissionId, Version(row), ordered.ToArray());
    }

    public Task<RepairWorkflowResult> ReadAsync(RepairLateClaimScope scope, Guid? claim, Guid? afterId, int limit, string? state, CancellationToken token)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var result = await ReadCore(scope, claim, afterId, limit, state, token);
            await transaction.CommitAsync(token);
            return result;
        });

    private async Task<RepairWorkflowResult> ReadCore(RepairLateClaimScope scope, Guid? claim, Guid? afterId, int limit, string? state, CancellationToken token)
    {
        try
        {
            await Guard(scope, false, token);
            if (limit is < 1 or > 100 || state is not null && !States.Contains(state, StringComparer.Ordinal)) Deny(400, "validation_error");
            var query = Claims.AsNoTracking().Where(x => x.ProjectId == scope.ProjectId && x.PackageId == scope.PackageId &&
                x.ItemId == scope.ItemId && x.TaskId == scope.TaskId && (scope.Role != UserRoleCode.RepairCrew || x.CrewId == scope.ActorId));
            if (claim is { } id)
            {
                var row = await query.SingleOrDefaultAsync(x => x.Id == id, token);
                if (row is null) Deny(404, "not_found");
                return new(200, Value: await View(row, token), Version: Version(row));
            }
            if (state is not null) query = query.Where(x => x.State == state);
            if (afterId is { } after)
            {
                if (!await query.AnyAsync(x => x.Id == after, token)) Deny(400, "validation_error");
                query = query.Where(x => x.Id.CompareTo(after) > 0);
            }
            var rows = await query.OrderBy(x => x.Id).Take(limit + 1).ToArrayAsync(token);
            return new(200, Value: new RepairLateClaimPage(rows.Take(limit).Select(x => new RepairLateClaimListItem(x.Id,
                x.TaskId, x.CrewId, x.State, x.Revision, x.CreatedAt, Version(x))).ToArray(), rows.Length > limit ? rows[limit - 1].Id : null));
        }
        catch (Denied denied) { return denied.Result; }
    }
}
