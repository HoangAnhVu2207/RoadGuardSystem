using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    public async Task<RepairWorkflowResult> ReadPointHistoryAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        Guid? afterEntryId, Func<CancellationToken, Task<bool>> projectGuard, CancellationToken token)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew)) return new(403, "access_forbidden");
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                await Anh02ReceiptAuthority.LockAsync(db, actor, project, token);
                if (!await HasAuthorityAsync(db, actor, role, project, clock.GetUtcNow(), token) || !await projectGuard(token))
                    Deny(403, "access_forbidden");
                var point = await Points.AsNoTracking().SingleOrDefaultAsync(x => x.Id == pointId && x.ProjectId == project, token);
                var source = await Observations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == pointId && x.ProjectId == project, token);
                if (point is null || source is null || (role == UserRoleCode.RepairCrew ? point.CrewId != actor : source.State == "DRAFT"))
                    Deny(404, "not_found");
                var query = db.Set<FieldRepairPointEntry>().AsNoTracking().Where(x => x.PointId == pointId && x.ProjectId == project);
                if (afterEntryId is Guid after)
                {
                    var marker = await query.SingleOrDefaultAsync(x => x.Id == after, token);
                    if (marker is null) Deny(400, "validation_error");
                    query = query.Where(x => x.RecordedAt > marker.RecordedAt || x.RecordedAt == marker.RecordedAt && x.Id.CompareTo(after) > 0);
                }
                var page = await query.OrderBy(x => x.RecordedAt).ThenBy(x => x.Id).Take(101).ToArrayAsync(token);
                var ids = page.Take(100).Select(x => x.Id).ToArray();
                var photos = await db.Set<FieldRepairPointEvidence>().AsNoTracking().Where(x => x.PointId == pointId && ids.Contains(x.EntryId)).ToArrayAsync(token);
                var receipts = await db.Set<FieldRepairPointReceipt>().AsNoTracking().Where(x => ids.Contains(x.EntryId)).ToDictionaryAsync(x => x.EntryId, token);
                var entries = page.Take(100).Select(entry =>
                {
                    if (!receipts.TryGetValue(entry.Id, out var stored)) Deny(409, "point_history_receipt_unavailable");
                    var receipt = JsonSerializer.Deserialize<Mutation>(stored.OutcomeJson, Json)!;
                    var outcome = receipt.Value.Deserialize<FieldPointActionView>(Json)!;
                    return new FieldPointHistoryEntry(entry.Id, entry.OriginId, entry.ActorId, entry.Kind, entry.RecordedAt, entry.ContentHash,
                        JsonSerializer.Deserialize<JsonElement>(entry.PayloadJson, Json), PhotoInputs(photos.Where(x => x.EntryId == entry.Id).ToArray()), outcome.ReasonCodes, receipt.Version);
                }).ToArray();
                var pointView = await PointViewAsync(point, source, token);
                var view = new FieldPointHistoryView(pointView, point.ParentStartOriginId, point.OriginalWindowStartedAt,
                    pointView.ExecutionTimeBasis, entries, page.Length > 100 ? entries[^1].Id : null);
                await tx.CommitAsync(token);
                return new RepairWorkflowResult(200, Value: view, Version: RoadCoverageResolver.Hash(view));
            });
        }
        catch (Denied denial) { return denial.Result; }
    }
}
