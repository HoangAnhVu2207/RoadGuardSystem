using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Devices;
using RoadGuardSystem.Repositories.Devices;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;

namespace RoadGuardSystem.Repositories.Implementations.Devices;

public sealed class DroneRegistryRepository(RoadGuardDbContext db, IdempotencyOperationService receipts, TimeProvider clock) : IDroneRegistryRepository
{
    private const string Source = "drone.registry.v1";
    private const string Entity = "DroneDevice";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Fields = ["id", "serialNo", "model", "status", "checklistVersion", "version"];

    public async Task<DroneRegistryResult> ReadAsync(Guid actor, Guid? id, string? status, Guid? afterId, int take, CancellationToken token, string? sort = null, string? search = null)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                await Guard(actor, token);
                var query = db.DroneDevices.AsNoTracking();
                if (id.HasValue) query = query.Where(x => x.Id == id.Value);
                if (status is not null) { var filter = Parse(status); query = query.Where(x => x.Status == filter); }
                if (search != null)
                    query = query.Where(x => EF.Functions.Collate(x.SerialNo, "Latin1_General_100_CI_AS").Contains(search));
                var model = sort is "modelAsc" or "modelDesc";
                var desc = sort is "serialNoDesc" or "modelDesc";
                if (afterId is Guid anchor)
                {
                    if (sort == null) query = query.Where(x => x.Id.CompareTo(anchor) > 0);
                    else
                    {
                        var previous = await query.SingleOrDefaultAsync(x => x.Id == anchor, token);
                        if (previous == null) return new DroneRegistryResult(400, "validation_error");
                        var key = model ? previous.Model : previous.SerialNo;
                        query = query.Where(x => model && x.Model == null && key != null ||
                            key != null && (model == false || x.Model != null) && (desc ? (model ? x.Model : x.SerialNo)!.CompareTo(key) < 0
                                                       : (model ? x.Model : x.SerialNo)!.CompareTo(key) > 0) ||
                            (model ? x.Model : x.SerialNo) == key && x.Id.CompareTo(anchor) > 0);
                    }
                }
                var ordered = sort == null ? query.OrderBy(x => x.Id)
                    : desc ? query.OrderBy(x => model && x.Model == null).ThenByDescending(x => model ? x.Model : x.SerialNo).ThenBy(x => x.Id)
                           : query.OrderBy(x => model && x.Model == null).ThenBy(x => model ? x.Model : x.SerialNo).ThenBy(x => x.Id);
                var rows = await ordered.Take(take).ToArrayAsync(token);
                var ids = rows.Select(x => x.Id).ToArray();
                var generations = await Events().Where(x => ids.Contains(x.EntityId)).GroupBy(x => x.EntityId)
                    .Select(g => new { Id = g.Key, Count = g.LongCount() }).ToDictionaryAsync(x => x.Id, x => x.Count, token);
                var views = rows.Select(x => View(x, generations.GetValueOrDefault(x.Id))).ToArray();
                await tx.CommitAsync(token);
                return id.HasValue ? views.Length == 0 ? new DroneRegistryResult(404, "not_found") : new(200, Item: views[0]) : new(200, Items: views);
            });
        }
        catch (Denied error) { return error.Result; }
    }

    public Task<DroneRegistryResult> WriteAsync(Guid actor, DroneRegistryWrite command, Guid? correlationId, CancellationToken token)
        => WriteCoreAsync(actor, command, correlationId, true, token);

    private async Task<DroneRegistryResult> WriteCoreAsync(Guid actor, DroneRegistryWrite command, Guid? correlationId, bool recoverRace, CancellationToken token)
    {
        try
        {
            var creating = command.Id is null;
            var operation = creating ? "drone.registry.create.v1" : "drone.registry.update.v1";
            var hash = Hash(JsonSerializer.SerializeToUtf8Bytes(command, Json));
            var result = await receipts.ExecuteSerializableAsync(actor, null, operation, command.Key, hash, async ct =>
            {
                await Guard(actor, ct);
                DroneDevice? current;
                if (creating)
                {
                    current = await db.DroneDevices.FromSqlInterpolated($"SELECT * FROM [DroneDevices] WITH (UPDLOCK,HOLDLOCK) WHERE [SerialNo]={command.SerialNo}").SingleOrDefaultAsync(ct);
                    if (current is not null) throw new Denied(409, "drone_serial_conflict");
                }
                else
                {
                    current = await db.DroneDevices.FromSqlInterpolated($"SELECT * FROM [DroneDevices] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={command.Id}").SingleOrDefaultAsync(ct);
                    if (current is null) throw new Denied(404, "not_found");
                }
                var generation = current is null ? 0 : await Events().LongCountAsync(x => x.EntityId == current.Id, ct);
                var before = current is null ? null : View(current, generation);
                if (before is not null && before.Version != command.ExpectedVersion) throw new Denied(409, "concurrency_conflict");
                if (current is null) { current = DroneDevice.Create(Guid.NewGuid(), command.SerialNo!, Parse(command.Status!), command.Model, command.ChecklistVersion); db.DroneDevices.Add(current); }
                else current.Update(command.StatusSpecified ? Parse(command.Status!) : current.Status,
                    command.ModelSpecified ? command.Model : current.Model, command.ChecklistVersionSpecified ? command.ChecklistVersion : current.ChecklistVersion);
                var after = View(current, generation + 1);
                var operationId = Guid.NewGuid();
                db.AuditLogs.Add(AuditLog.Create(operationId, actor, clock.GetUtcNow(), operation, Entity, current.Id,
                    before is null ? null : JsonSerializer.Serialize(before, Json), JsonSerializer.Serialize(after, Json),
                    command.Reason, Source, correlationId, Fields));
                await db.SaveChangesAsync(ct);
                return (operationId, JsonSerializer.Serialize(after, Json));
            }, token, ct => Guard(actor, ct));
            return result.Status == IdempotencyOperationStatus.Conflict ? new(409, "idempotency_key_reused")
                : new(result.Status == IdempotencyOperationStatus.Replayed || !creating ? 200 : 201, Item: JsonSerializer.Deserialize<DroneRegistryFact>(result.OutcomeJson, Json));
        }
        catch (Denied error) when (recoverRace && error.Result.Status == 409)
        {
            // A competing same-key write may have committed while this handler waited for the row.
            // Re-enter the receipt lookup once after rollback; never bypass its current-authority guard.
            db.ChangeTracker.Clear();
            return await WriteCoreAsync(actor, command, correlationId, false, token);
        }
        catch (Denied error) { db.ChangeTracker.Clear(); return error.Result; }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 }) { db.ChangeTracker.Clear(); return new(409, "drone_serial_conflict"); }
    }
    private IQueryable<AuditLog> Events() => db.AuditLogs.AsNoTracking().Where(x => x.EntityType == Entity && x.Source == Source);
    private async Task Guard(Guid actor, CancellationToken token)
    {
        await Anh02ReceiptAuthority.LockAsync(db, actor, null, token);
        if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(actor, UserRoleCode.Supervisor, token)) throw new Denied(403, "access_forbidden");
    }
    private static DroneDeviceStatus Parse(string status) => status switch { "ACTIVE" => DroneDeviceStatus.Active, "MAINTENANCE" => DroneDeviceStatus.Maintenance, "RETIRED" => DroneDeviceStatus.Retired, _ => throw new ArgumentOutOfRangeException(nameof(status)) };
    private static DroneRegistryFact View(DroneDevice row, long generation) => new(row.Id, row.SerialNo, row.Model, row.Status.ToString().ToUpperInvariant(), row.ChecklistVersion,
        Hash(JsonSerializer.SerializeToUtf8Bytes(new { row.Id, row.SerialNo, row.Model, row.Status, row.ChecklistVersion, generation }, Json)));
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private sealed class Denied(int status, string code) : Exception { public DroneRegistryResult Result { get; } = new(status, code); }
}
