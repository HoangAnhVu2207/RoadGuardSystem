using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

internal static class OfflineTimeAssessmentReadback
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static async Task<RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs.RepairExecutionSyncFact?> ReadSyncAsync(
        RoadGuardDbContext db, Guid project, Guid effect, Guid origin, Guid actor, Guid task, Guid assignment, string hash, CancellationToken token)
    {
        return await (from binding in db.Set<OfflineOperationBinding>().AsNoTracking()
                      join admission in db.Set<OfflineOperationAdmission>().AsNoTracking() on binding.Id equals admission.BindingId
                      join result in db.Set<OfflineOperationResult>().AsNoTracking() on admission.Id equals result.AdmissionId
                      where binding.ProjectId == project && binding.EffectId == effect && binding.OriginId == origin &&
                          binding.OriginalActorId == actor && binding.TaskId == task && binding.AssignmentId == assignment && binding.CorePayloadHash == hash &&
                          admission.ProjectId == project && result.ProjectId == project && result.EffectId == effect && result.OriginId == origin && result.DurableAck
                      orderby result.RecordedAt descending, result.Id
                      select new RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs.RepairExecutionSyncFact(result.State, result.DurableAck))
            .FirstOrDefaultAsync(token);
    }
    internal static async Task<OfflineTimeAssessment?> ReadAsync(RoadGuardDbContext db, Guid project, Guid effect,
        Guid origin, Guid actor, Guid task, Guid assignment, string hash, CancellationToken token)
    {
        var rows = await (from binding in db.Set<OfflineOperationBinding>().AsNoTracking()
                          join admission in db.Set<OfflineOperationAdmission>().AsNoTracking() on binding.Id equals admission.BindingId
                          join result in db.Set<OfflineOperationResult>().AsNoTracking() on admission.Id equals result.AdmissionId
                          where binding.ProjectId == project && binding.EffectId == effect && binding.OriginId == origin &&
                              binding.OriginalActorId == actor && binding.TaskId == task && binding.AssignmentId == assignment && binding.CorePayloadHash == hash &&
                              admission.ProjectId == project && result.ProjectId == project && result.EffectId == effect && result.DurableAck
                          orderby admission.AdmittedAt, admission.Id
                          select new { admission.Id, admission.ScopeFactsJson, admission.AdmittedAt }).ToArrayAsync(token);
        if (rows.Length == 0) return null; // Online is a different source.
        using var source = JsonDocument.Parse(rows[0].ScopeFactsJson);
        return source.RootElement.TryGetProperty("timeAssessment", out var stored)
            ? stored.Deserialize<OfflineTimeAssessment>(Json)
            : new(OfflineTimeEvaluator.Algorithm, 1, "METADATA_MISSING", ["TIME_METADATA_NOT_PROVIDED"], null, null, null, rows[0].AdmittedAt, AdmissionId: rows[0].Id);
    }
}
