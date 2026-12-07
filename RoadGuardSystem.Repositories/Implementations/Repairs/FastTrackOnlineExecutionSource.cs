using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

internal static class FastTrackOnlineExecutionSource
{
    internal static async Task<bool> ExistsAsync(RoadGuardDbContext db, RepairFieldTaskBinding binding, Guid effect,
        Guid origin, Guid canonical, string hash, string kind, RepairTimeProvenance provenance,
        DateTimeOffset? verified, DateTimeOffset received, CancellationToken token)
    {
        if (provenance != RepairTimeProvenance.VerifiedOnline || verified != received || verified is null) return false;
        if (await db.Set<OfflineOperationBinding>().AnyAsync(x => x.ProjectId == binding.ProjectId &&
            (x.EffectId == effect || x.OriginId == origin), token)) return false;
        var operation = kind == "REPAIR_EXECUTION_START" ? "h4.repair.execution-start.v1" : "h4.repair.execution-finish.v1";
        return await db.Set<FieldInspectionOperationOrigin>().AnyAsync(x => x.Id == canonical &&
            x.ProjectId == binding.ProjectId && x.Kind == kind && x.OriginId == origin && x.EffectId == effect &&
            x.TaskId == binding.TaskId && x.OriginalActorId == binding.CrewId && x.ContentHash == hash, token) &&
            await db.IdempotencyRecords.AnyAsync(x => x.ActorUserId == binding.CrewId && x.ProjectId == binding.ProjectId &&
                x.Operation == operation && x.OperationId == effect, token);
    }
}
