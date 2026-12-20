using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Integration;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class DefectGroupRepository(RoadGuardDbContext db, IdempotencyOperationService receipts,
    IFieldInspectionWorkflowRepository field, TimeProvider clock) : IDefectGroupRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed class Denied(int status, string code, object? details = null) : Exception
    { public DefectGroupResult Result { get; } = new(status, code, details); }
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Deny(int status, string code, object? details = null) => throw new Denied(status, code, details);
    private sealed class ExistingReceipt : Exception { }
    private static string Version(DefectGroup group) => Convert.ToBase64String(group.RowVersion);
    private static string Encode(object value) => JsonSerializer.Serialize(value, Json);

    public async Task<DefectGroupResult> ExecuteAsync(DefectGroupCommand command,
        Func<CancellationToken, Task<bool>> projectGuard, CancellationToken cancellationToken)
    {
        var c = command;
        async Task Guard(CancellationToken token)
        {
            await Anh02ReceiptAuthority.LockAsync(db, c.ActorId, c.ProjectId, token);
            if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(c.ActorId, c.Role, token) ||
                !await projectGuard(token)) Deny(403, "access_forbidden");
            if (!await db.Projects.AnyAsync(x => x.Id == c.ProjectId, token)) Deny(404, "not_found");
            if (c.GroupId is Guid group) await GroupAsync(c.ProjectId, group, token);
        }
        try
        {
            if (c.Action is "list" or "get" or "history" or "batches" or "batch" or "batch-history" or "preview")
            {
                return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                    await Guard(cancellationToken);
                    var value = c.Action == "preview" ? await PreviewAsync(c, projectGuard, cancellationToken)
                        : await ReadAsync(c, cancellationToken);
                    await tx.CommitAsync(cancellationToken);
                    return value;
                });
            }
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            { c.ProjectId, c.GroupId, c.ResourceId, c.Action, c.Input, c.ExpectedVersion }, Json))).ToLowerInvariant();
            var outcome = await receipts.ExecuteSerializableAsync(c.ActorId, c.ProjectId, "field.group." + c.Action + ".v1",
                c.Key!, fingerprint, async token =>
                {
                    await Guard(token);
                    // Another identical command may have committed while this request waited for authority locks.
                    // Prefer its durable receipt before evaluating the now-changed group ETag.
                    if (await db.IdempotencyRecords.AsNoTracking().AnyAsync(x => x.ActorUserId == c.ActorId &&
                        x.ProjectId == c.ProjectId && x.Operation == "field.group." + c.Action + ".v1" &&
                        x.IdempotencyKey == c.Key, token)) throw new ExistingReceipt();
                    var value = await MutateAsync(c, projectGuard, token);
                    return (Guid.NewGuid(), Encode(value));
                }, cancellationToken, receiptAccessGuard: Guard);
            if (outcome.Status == IdempotencyOperationStatus.Conflict) return new(409, "idempotency_key_reused");
            var decoded = JsonSerializer.Deserialize<DefectGroupResult>(outcome.OutcomeJson, Json)!;
            return decoded with
            {
                Status = outcome.Status == IdempotencyOperationStatus.Replayed ? 200 : decoded.Status,
                Replayed = outcome.Status == IdempotencyOperationStatus.Replayed
            };
        }
        catch (ExistingReceipt) { db.ChangeTracker.Clear(); return await ExecuteAsync(command, projectGuard, cancellationToken); }
        catch (Denied error) { db.ChangeTracker.Clear(); return error.Result; }
        catch (FieldCoreRejectedException error)
        { db.ChangeTracker.Clear(); return new(error.Result.Status, error.Result.Code); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new(412, "concurrency_conflict"); }
        catch (ArgumentException) { db.ChangeTracker.Clear(); return new(400, "validation_error"); }
    }

    private async Task<DefectGroup> GroupAsync(Guid project, Guid id, CancellationToken token)
    {
        var group = await db.Set<DefectGroup>().FromSqlInterpolated(
            $"SELECT * FROM [DefectGroups] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={id}").SingleOrDefaultAsync(token);
        if (group is null || group.ProjectId != project) Deny(404, "not_found");
        return group;
    }

    private static void CheckVersion(DefectGroup group, string? expected)
    {
        if (Version(group) != expected) Deny(412, "concurrency_conflict");
        if (group.Status != DefectGroupStatus.Active) Deny(409, "group_closed");
    }

    private async Task CheckDefectsAsync(Guid project, IReadOnlyList<DefectGroupMemberInput> items, CancellationToken token)
    {
        if (items is null || items.Count is < 1 or > 100 || items.Any(x => x is null || x.DefectId == Guid.Empty ||
            string.IsNullOrWhiteSpace(x.DefectVersion)) || items.Select(x => x.DefectId).Distinct().Count() != items.Count)
            Deny(400, "validation_error");
        foreach (var item in items.OrderBy(x => x.DefectId))
        {
            var defect = await db.Defects.FromSqlInterpolated(
                $"SELECT * FROM [Defects] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={item.DefectId}").AsNoTracking().SingleOrDefaultAsync(token);
            if (defect is null || defect.ProjectId != project) Deny(404, "not_found");
            var actual = await db.Defects.Where(x => x.Id == item.DefectId).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync(token);
            if (Convert.ToBase64String(actual) != item.DefectVersion) Deny(412, "defect_version_conflict");
        }
    }

    private void History(DefectGroupCommand c, Guid group, Guid? batch, object payload)
        => db.Add(DefectGroupHistory.Create(group, batch, c.ActorId, c.Action, Encode(payload), clock.GetUtcNow()));

    private async Task<DefectGroupResult> MutateAsync(DefectGroupCommand c,
        Func<CancellationToken, Task<bool>> projectGuard, CancellationToken token)
    {
        if (c.Action == "create")
        {
            var input = (DefectGroupCreateInput)c.Input!;
            await CheckDefectsAsync(c.ProjectId, input.Defects, token);
            var created = DefectGroup.Create(Guid.NewGuid(), c.ProjectId, input.DisplayName, c.ActorId, clock.GetUtcNow());
            db.Add(created);
            foreach (var item in input.Defects)
                db.Add(DefectGroupMember.Create(Guid.NewGuid(), created.Id, item.DefectId, item.DefectVersion, c.ActorId, clock.GetUtcNow()));
            History(c, created.Id, null, new { defectIds = input.Defects.Select(x => x.DefectId) });
            await db.SaveChangesAsync(token);
            return new(201, Value: await GroupViewAsync(created, token), Version: Version(created));
        }
        var group = await GroupAsync(c.ProjectId, c.GroupId!.Value, token);
        CheckVersion(group, c.ExpectedVersion);
        if (c.Action == "add")
        {
            var input = (DefectGroupMembersInput)c.Input!;
            await CheckDefectsAsync(c.ProjectId, input.Defects, token);
            var ids = input.Defects.Select(x => x.DefectId).ToArray();
            if (await db.Set<DefectGroupMember>().AnyAsync(x => x.GroupId == group.Id && ids.Contains(x.DefectId) && x.RemovedAt == null, token))
                Deny(409, "member_already_present");
            foreach (var item in input.Defects)
                db.Add(DefectGroupMember.Create(Guid.NewGuid(), group.Id, item.DefectId, item.DefectVersion, c.ActorId, clock.GetUtcNow()));
            group.Touch();
            History(c, group.Id, null, new { defectIds = ids });
        }
        else if (c.Action == "remove")
        {
            var member = await db.Set<DefectGroupMember>().SingleOrDefaultAsync(x => x.GroupId == group.Id &&
                x.DefectId == c.ResourceId && x.RemovedAt == null, token);
            if (member is null) Deny(404, "not_found");
            var input = (DefectGroupReasonInput)c.Input!;
            member.Remove(input.Reason, clock.GetUtcNow()); group.Touch();
            History(c, group.Id, null, new { defectId = c.ResourceId, reason = input.Reason.Trim() });
        }
        else if (c.Action == "close")
        {
            var input = (DefectGroupReasonInput)c.Input!;
            if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000) Deny(400, "validation_error");
            var closingGroupId = group.Id;
            if (await (from item in db.Set<MeasurementBatchItem>()
                       join batch in db.Set<MeasurementBatch>() on item.BatchId equals batch.Id
                       join task in db.FieldInspectionTasks on item.FieldTaskId equals task.Id
                       where batch.GroupId == closingGroupId && task.Status != FieldInspectionTaskStatus.Completed &&
                           task.Status != FieldInspectionTaskStatus.Cancelled
                       select item.Id).AnyAsync(token)) Deny(409, "group_has_open_tasks");
            group.Close(clock.GetUtcNow()); History(c, group.Id, null, new { reason = input.Reason.Trim() });
        }
        else if (c.Action == "dispatch")
        {
            var input = (MeasurementBatchInput)c.Input!;
            await CheckBatchAsync(c, input, projectGuard, token);
            var batch = MeasurementBatch.Create(Guid.NewGuid(), c.ProjectId, group.Id, input.AssignedToUserId,
                input.DueAt, input.Instructions, c.ActorId, clock.GetUtcNow(), input.ParentBatchId);
            db.Add(batch);
            group.Touch();
            await db.SaveChangesAsync(token);
            foreach (var point in input.Items.OrderBy(x => x.DefectId))
            {
                FieldWorkflowResultFact result;
                try { result = await field.ApplyInTransactionAsync(FieldCommand(c, point, input), projectGuard, token); }
                catch (FieldCoreRejectedException error)
                { Deny(error.Result.Status, error.Result.Code ?? "field_admission_failed", new { defectId = point.DefectId }); throw; }
                if (result.Status >= 400) Deny(result.Status, result.Code ?? "field_admission_failed");
                var taskId = JsonSerializer.SerializeToElement(result.Value, Json).GetProperty("id").GetGuid();
                db.Add(MeasurementBatchItem.Create(Guid.NewGuid(), batch.Id, point.DefectId, point.DefectVersion, taskId));
            }
            History(c, group.Id, batch.Id, new { batchId = batch.Id, itemCount = input.Items.Count, input.ParentBatchId });
            await db.SaveChangesAsync(token);
            return new(201, Value: await BatchViewAsync(c, batch, token), Version: Convert.ToBase64String(batch.RowVersion));
        }
        else Deny(400, "validation_error");
        await db.SaveChangesAsync(token);
        return new(201, Value: await GroupViewAsync(group, token), Version: Version(group));
    }

    private static FieldWorkflowCommand FieldCommand(DefectGroupCommand c, MeasurementBatchPointInput point, MeasurementBatchInput input)
        => new(c.ProjectId, null, "create", (FieldTaskCreateInputFact)point.ToField(input), null, null,
            new(c.ActorId, c.Role, c.ActorId, "DIRECT", true));

    private async Task<List<object>> CheckBatchAsync(DefectGroupCommand c, MeasurementBatchInput input,
        Func<CancellationToken, Task<bool>> projectGuard, CancellationToken token, bool preview = false)
    {
        if (input.Items is null || input.Items.Count is < 1 or > 100 || input.Items.Any(x => x is null || x.DefectId == Guid.Empty) ||
            input.Items.Select(x => x.DefectId).Distinct().Count() != input.Items.Count || input.ParentBatchId == Guid.Empty ||
            input.AssignedToUserId == Guid.Empty || input.Instructions?.Length > 2000) Deny(400, "validation_error");
        if (input.ParentBatchId is Guid parent && !await db.Set<MeasurementBatch>().AnyAsync(x =>
            x.Id == parent && x.GroupId == c.GroupId && x.ProjectId == c.ProjectId, token)) Deny(409, "parent_batch_mismatch");
        var members = await db.Set<DefectGroupMember>().Where(x => x.GroupId == c.GroupId && x.RemovedAt == null)
            .Select(x => x.DefectId).ToArrayAsync(token);
        var results = new List<object>();
        foreach (var point in input.Items.OrderBy(x => x.DefectId))
        {
            var result = !members.Contains(point.DefectId) ? new FieldWorkflowResultFact(409, "defect_not_group_member") :
                await field.PreviewCreateInTransactionAsync(FieldCommand(c, point, input), projectGuard, token);
            if (result.Status < 400 && await db.FieldInspectionTasks.AnyAsync(x => x.ProjectId == c.ProjectId &&
                x.DefectId == point.DefectId && x.Status != FieldInspectionTaskStatus.Completed &&
                x.Status != FieldInspectionTaskStatus.Cancelled && x.Status != FieldInspectionTaskStatus.Rejected, token))
                result = new(409, "field_task_already_open");
            if (!preview && result.Status >= 400) Deny(result.Status, result.Code ?? "field_admission_failed", new { defectId = point.DefectId });
            results.Add(new { point.DefectId, eligible = result.Status < 400, status = result.Status, reasonCode = result.Code });
        }
        return results;
    }

    private async Task<DefectGroupResult> PreviewAsync(DefectGroupCommand c,
        Func<CancellationToken, Task<bool>> projectGuard, CancellationToken token)
    {
        var group = await GroupAsync(c.ProjectId, c.GroupId!.Value, token);
        CheckVersion(group, c.ExpectedVersion);
        var points = await CheckBatchAsync(c, (MeasurementBatchInput)c.Input!, projectGuard, token, preview: true);
        return new(200, Value: new { groupId = group.Id, groupVersion = Version(group), items = points }, Version: Version(group));
    }
}
