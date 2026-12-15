using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.Repositories.Defects;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;

namespace RoadGuardSystem.Repositories.Implementations.Defects;

public sealed class DefectTypeAdminRepository(RoadGuardDbContext db) : IDefectTypeAdminRepository
{
    private const string AuditSource = "defect-type.admin.v1";
    private const string EntityType = "DefectType";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<DefectTypeAdminResult> ListAsync(Guid actor, CancellationToken token)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                await GuardAsync(actor, token);
                var rows = await db.DefectTypes.AsNoTracking().OrderBy(row => row.Code).ToArrayAsync(token);
                var generations = await Events().GroupBy(row => row.EntityId)
                    .Select(group => new { Id = group.Key, Count = group.LongCount() }).ToDictionaryAsync(row => row.Id, row => row.Count, token);
                var views = rows.Select(row => View(row, generations.GetValueOrDefault(EntityId(row.Code)))).ToArray();
                await tx.CommitAsync(token);
                return new DefectTypeAdminResult(200, Items: views);
            });
        }
        catch (Denied error) { return error.Result; }
    }

    private IQueryable<AuditLog> Events() => db.AuditLogs.AsNoTracking().Where(row =>
        row.EntityType == EntityType && row.Source == AuditSource);

    private async Task GuardAsync(Guid actor, CancellationToken token)
    {
        await Anh02ReceiptAuthority.LockAsync(db, actor, null, token);
        if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(actor, UserRoleCode.Supervisor, token))
            throw new Denied(403, "access_forbidden");
    }

    private static Guid EntityId(string code) => new(SHA256.HashData(Encoding.UTF8.GetBytes(code.ToUpperInvariant())).AsSpan(0, 16));

    private static DefectTypeAdminFact View(DefectType row, long generation)
        => new(row.Code, row.Name, row.Description, row.IsActive,
            Hash(JsonSerializer.SerializeToUtf8Bytes(new { row.Code, row.Name, row.Description, row.IsActive, generation }, Json)));

    private static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();

    private sealed class Denied(int status, string code) : Exception
    {
        public DefectTypeAdminResult Result { get; } = new(status, code);
    }
}