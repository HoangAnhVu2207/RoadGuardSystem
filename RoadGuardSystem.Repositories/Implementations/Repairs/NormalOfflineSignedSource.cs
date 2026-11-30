using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

// Revalidates retained signed identity/integrity, NOT historical clock accuracy or current execution permission.
internal static class NormalOfflineSignedSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Admission(Guid BindingId, Guid AdmissionId, Guid BatchId, Guid OriginalActorId, Guid ImporterId, string Mode);

    internal static async Task<Admission?> ReadAsync(RoadGuardDbContext db, RepairFieldTaskBinding task,
        Guid effect, Guid origin, Guid canonical, string hash, string kind, CancellationToken token)
    {
        var binding = await db.Set<OfflineOperationBinding>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.ProjectId == task.ProjectId && x.OriginId == origin, token);
        if (binding is null || binding.Kind != kind || binding.EffectId != effect || binding.RepairResourceId != task.ItemId ||
            binding.TaskId != task.TaskId || binding.AssignmentId != task.AssignmentId || binding.OriginalActorId != task.CrewId ||
            binding.CorePayloadHash != hash || Digest(binding.EnvelopeJson) != binding.EnvelopeHash) return null;
        if (!await db.Set<FieldInspectionOperationOrigin>().AnyAsync(x => x.Id == canonical && x.ProjectId == task.ProjectId &&
            x.Kind == kind && x.OriginId == origin && x.EffectId == effect && x.TaskId == task.TaskId &&
            x.OriginalActorId == task.CrewId && x.ContentHash == hash, token)) return null;
        var retained = await (from result in db.Set<OfflineOperationResult>().AsNoTracking()
                              join admission in db.Set<OfflineOperationAdmission>().AsNoTracking() on result.AdmissionId equals admission.Id
                              join batch in db.Set<OfflineSyncBatch>().AsNoTracking() on admission.BatchId equals batch.Id
                              join source in db.Set<OfflineDeviceRegistration>().AsNoTracking() on batch.SourceDeviceRegistrationId equals source.Id
                              join snapshot in db.Set<OfflineTaskSnapshot>().AsNoTracking() on binding.SnapshotId equals snapshot.Id
                              where result.ProjectId == task.ProjectId && result.OriginId == origin && result.EffectId == effect && result.DurableAck &&
                                  result.BatchId == batch.Id && admission.ProjectId == task.ProjectId && admission.BindingId == binding.Id &&
                                  batch.ProjectId == task.ProjectId && batch.CurrentImporterId == admission.CurrentImporterId && batch.GrantId == admission.GrantId &&
                                  source.Id == binding.SourceDeviceRegistrationId && source.ProjectId == task.ProjectId && source.ActorId == task.CrewId &&
                                  snapshot.ProjectId == task.ProjectId && snapshot.TaskId == task.TaskId && snapshot.AssignmentId == task.AssignmentId &&
                                  snapshot.OriginalActorId == task.CrewId && snapshot.DeviceRegistrationId == source.Id
                              orderby admission.Id
                              select new { admission, batch, source, snapshot }).ToArrayAsync(token);
        foreach (var row in retained)
        {
            try
            {
                var batch = row.batch;
                if (batch.AttachedPayloadJson is null || batch.AttachedPayloadHash != Digest(batch.AttachedPayloadJson) ||
                    batch.ContentHash != Digest(batch.SignedDescriptorJson)) continue;
                var operation = JsonSerializer.Deserialize<OfflineOperationData>(binding.EnvelopeJson, Json);
                if (operation is null || operation.SchemaVersion is not (1 or 2) || operation.Kind != kind || operation.OriginId != origin || operation.EffectId != effect ||
                    operation.OriginalActorId != task.CrewId || operation.SourceDeviceId != row.source.DeviceId || operation.TaskId != task.TaskId ||
                    operation.AssignmentId != task.AssignmentId || operation.SnapshotId != row.snapshot.Id || operation.TaskVersion != row.snapshot.TaskVersion ||
                    operation.CorePayloadHash != hash || operation.Repair?.ResourceId != task.ItemId) continue;
                var core = kind == "REPAIR_EXECUTION_START" && operation.Repair.Start is { } start && operation.Repair.Action == "execution-start" && start.OriginId == origin
                    ? RepairCommandCoreHash.ExecutionStart(task.TaskId, task.ItemId, task.CrewId, start)
                    : kind == "REPAIR_EXECUTION_FINISH" && operation.Repair.Finish is { } finish && operation.Repair.Action == "execution-finish" && finish.OriginId == origin
                        ? RepairCommandCoreHash.ExecutionFinish(task.TaskId, task.ItemId, task.CrewId, finish) : null;
                if (core != hash || row.source.RoleSnapshot != RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode.RepairCrew) continue;
                if (kind == "REPAIR_EXECUTION_START")
                {
                    var input = operation.Repair.Start!;
                    if (!await db.Set<RepairExecutionStart>().AnyAsync(x => x.Id == effect && x.OriginId == input.OriginId &&
                        x.ClaimedAt == input.ClaimedAt && x.AssessmentId == input.AssessmentId && x.FirstStartId == input.FieldFirstStartId &&
                        x.OperationOriginId == canonical && x.ContentHash == hash, token)) continue;
                }
                else
                {
                    var input = operation.Repair.Finish!;
                    if (!await db.Set<RepairExecutionFinish>().AnyAsync(x => x.Id == effect && x.OriginId == input.OriginId &&
                        x.ClaimedAt == input.ClaimedAt && x.ExecutionStartId == input.ExecutionStartId &&
                        x.OperationOriginId == canonical && x.ContentHash == hash, token)) continue;
                }
                OfflinePackageAuthentication.VerifyClaim(Encoding.UTF8.GetBytes(batch.SignedDescriptorJson), batch.SourceSignature, row.source.SigningPublicKey);
                var attached = JsonSerializer.Deserialize<OfflineSignedBatchData>(batch.AttachedPayloadJson, Json);
                if (attached is null || attached.BatchId != batch.SourceBatchId || attached.SourceDeviceRegistrationId != row.source.Id ||
                    attached.Signature != batch.SourceSignature || attached.Operations is null || attached.Operations.Count(x => x is not null &&
                        x.OriginId == origin && Digest(JsonSerializer.Serialize(x, Json)) == binding.EnvelopeHash) != 1) continue;
                using var document = JsonDocument.Parse(batch.SignedDescriptorJson); var manifest = document.RootElement;
                if (manifest.GetProperty("projectId").GetGuid() != task.ProjectId || manifest.GetProperty("sourceBatchId").GetGuid() != batch.SourceBatchId ||
                    manifest.GetProperty("sourceDeviceRegistrationId").GetGuid() != row.source.Id ||
                    manifest.GetProperty("items").EnumerateArray().Count(x => x.GetProperty("originId").GetGuid() == origin && x.GetProperty("effectId").GetGuid() == effect &&
                        x.GetProperty("kind").GetString() == kind && x.GetProperty("corePayloadHash").GetString() == hash && x.GetProperty("envelopeHash").GetString() == binding.EnvelopeHash &&
                        x.GetProperty("taskId").GetGuid() == task.TaskId && x.GetProperty("assignmentId").GetGuid() == task.AssignmentId &&
                        x.GetProperty("snapshotId").GetGuid() == row.snapshot.Id && x.GetProperty("repairResourceId").GetGuid() == task.ItemId) != 1) continue;
                // Successful immutable admission retains original Crew and actual importer, including DATA handover.
                return new(binding.Id, row.admission.Id, batch.Id, binding.OriginalActorId, batch.CurrentImporterId, row.admission.AdmissionMode);
            }
            catch (Exception ex) when (ex is JsonException or CryptographicException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        }
        return null;
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
