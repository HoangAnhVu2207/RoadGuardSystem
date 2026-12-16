using System.Text;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Offline;

public sealed partial class OfflineWorkflowRepository
{
    private sealed class CrewCaptureScope
    {
        public string State { get; set; } = "";
        public DateTimeOffset AcceptedAt { get; set; }
    }

    private sealed class StoredCrewCapture
    {
        public Guid Id { get; set; }
        public string SignedPayloadSha256 { get; set; } = "";
    }

    private Task<OfflineWorkflowFact> SynchronizeCrewCapturesAsync(OfflineWorkflowCommand command,
        OfflineWorkflowAlgorithms algorithms, Func<CancellationToken, Task> currentGuard,
        OfflineSignedBatchData input, CancellationToken cancellationToken)
    {
        if (command.Role != UserRoleCode.RepairCrew)
            throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        if (input.Operations.Length is < 1 or > 1000 || input.Operations.Any(op => op?.Kind != "CREW_TASK_CAPTURE"))
            throw new OfflineAdmissionRejectedException(400, "validation_error");

        return OwnTransactionAsync<OfflineWorkflowFact>(async token =>
        {
            await currentGuard(token);
            var source = await GuardSyncSourceAsync(command, input.SourceDeviceRegistrationId, token);
            var manifest = algorithms.CanonicalManifest(command.ProjectId, input.BatchId, source.Id,
                input.Operations.Select(algorithms.Describe).ToArray());
            OfflinePackageAuthentication.VerifyClaim(manifest, input.Signature, source.SigningPublicKey);
            await RequireCrewCaptureStorageAsync(token);
            var attached = Encoding.UTF8.GetString(algorithms.CanonicalAttachedPayload(input.BatchId, source.Id,
                input.Operations, input.Signature));
            var manifestJson = Encoding.UTF8.GetString(manifest);
            var stored = await db.Set<OfflineSyncBatch>().FromSqlInterpolated($"""
                SELECT * FROM dbo.OfflineSyncBatches WITH (UPDLOCK,HOLDLOCK)
                WHERE ProjectId={command.ProjectId} AND SourceDeviceRegistrationId={source.Id}
                  AND SourceBatchId={input.BatchId} AND CurrentImporterId={command.ActorId}
                """).AsNoTracking().SingleOrDefaultAsync(token);
            if (stored is not null && (stored.GrantId is not null || stored.ContentHash != Digest(manifestJson) ||
                stored.AttachedPayloadJson != attached))
                throw new OfflineAdmissionRejectedException(409, "origin_content_conflict");

            var batch = stored ?? OfflineSyncBatch.ReceiveAuthenticated(Guid.NewGuid(), command.ProjectId, input.BatchId,
                source.Id, command.ActorId, null, null, manifestJson, input.Signature, attached, clock.GetUtcNow());
            var items = await CrewCaptureBatchItemsAsync(command, algorithms, batch, input.Operations, stored is null, token);
            if (stored is null)
            {
                db.Add(batch);
                await db.SaveChangesAsync(token);
            }

            return new(200, Value: new OfflineBatchFact(batch.Id, items));
        }, cancellationToken);
    }

    private async Task RequireCrewCaptureStorageAsync(CancellationToken token)
    {
        var exists = await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskCaptureSources', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskResults', N'U') IS NOT NULL THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(token);
        if (exists != 1) throw new OfflineAdmissionRejectedException(503, "service_unavailable");
    }

    private async Task<OfflineItemFact[]> CrewCaptureBatchItemsAsync(OfflineWorkflowCommand command,
        OfflineWorkflowAlgorithms algorithms, OfflineSyncBatch batch, OfflineOperationData[] operations,
        bool canInsert, CancellationToken token)
    {
        var items = new List<OfflineItemFact>(operations.Length);
        foreach (var operation in operations)
        {
            var capture = operation.CrewCapture!;
            var scope = await db.Database.SqlQuery<CrewCaptureScope>($"""
                SELECT t.State, t.AcceptedAt
                FROM dbo.CrewTasks t WITH (HOLDLOCK)
                JOIN dbo.OfflineDeviceRegistrations d ON d.Id=t.DeviceRegistrationId AND d.ProjectId=t.ProjectId
                WHERE t.ProjectId={command.ProjectId} AND t.Id={operation.TaskId} AND t.CrewId={command.ActorId}
                    AND t.AssignmentId={operation.AssignmentId} AND t.RevisionId={capture.RevisionId}
                    AND t.DeviceRegistrationId={batch.SourceDeviceRegistrationId} AND t.DeviceId={operation.SourceDeviceId}
                    AND t.SnapshotId={operation.SnapshotId} AND t.TimeAnchorId={capture.TimeAnchorId}
                    AND t.Round={capture.Round} AND t.AcceptedAt IS NOT NULL
                    AND d.DeviceId=t.DeviceId AND d.ActorId=t.CrewId
                    AND NOT EXISTS (SELECT 1 FROM dbo.OfflineDeviceRegistrations newer
                        WHERE newer.ProjectId=d.ProjectId AND newer.ActorId=d.ActorId AND newer.DeviceId=d.DeviceId
                            AND newer.Revision>d.Revision)
                """).SingleOrDefaultAsync(token);
            if (scope is null || operation.OriginalActorId != command.ActorId ||
                capture.CapturedAt < scope.AcceptedAt || capture.CapturedAt > batch.ReceivedAt)
                throw new OfflineAdmissionRejectedException(422, "invalid_origin");

            var hash = algorithms.EnvelopeHash(operation);
            var rows = await db.Database.SqlQuery<StoredCrewCapture>($"""
                SELECT Id, SignedPayloadSha256 FROM dbo.CrewTaskCaptureSources WITH (UPDLOCK,HOLDLOCK)
                WHERE ProjectId={command.ProjectId} AND (OriginId={operation.OriginId} OR CaptureOriginId={capture.CaptureOriginId})
                """).Take(2).ToArrayAsync(token);
            if (rows.Length > 1 || rows.Length == 1 && rows[0].SignedPayloadSha256 != hash)
                throw new OfflineAdmissionRejectedException(409, "origin_content_conflict");

            var sourceId = rows.SingleOrDefault()?.Id;
            var replay = sourceId.HasValue;
            if (!replay)
            {
                if (!canInsert) throw new OfflineAdmissionRejectedException(409, "offline_admission_proof_unavailable");
                if (scope.State != "ACCEPTED" ||
                    await db.Database.SqlQuery<Guid>($"""
                        SELECT Id AS [Value] FROM dbo.CrewTaskResults
                        WHERE ProjectId={command.ProjectId} AND TaskId={operation.TaskId}
                          AND AssignmentId={operation.AssignmentId} AND Round={capture.Round}
                          AND ClientResultId={capture.ClientResultId}
                        """).AnyAsync(token))
                    throw new OfflineAdmissionRejectedException(422, "invalid_origin");

                if (capture.Purpose == CrewTaskCaptureDeclaration.CurrentConditionPurpose &&
                    (!await CrewIncidentCaptureScope.HasSchemaAsync(db, token) ||
                     !await CrewIncidentCaptureScope.IsOpenAttemptAsync(db, command.ProjectId, operation.TaskId,
                         operation.AssignmentId, capture.Round, capture.ClientResultId, capture.CapturedAt, token)))
                    throw new OfflineAdmissionRejectedException(422, "invalid_origin");

                sourceId = Guid.NewGuid();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO dbo.CrewTaskCaptureSources (Id, ProjectId, TaskId, AssignmentId, CrewId, RevisionId,
                        DeviceRegistrationId, DeviceId, SnapshotId, TimeAnchorId, Round, OriginId, CaptureOriginId,
                        ClientResultId, Purpose, ChecksumSha256, CapturedAt, Latitude, Longitude, AccuracyMeters, MediaType,
                        SizeBytes, SignedPayloadSha256, RecordedAt)
                    VALUES ({sourceId}, {command.ProjectId}, {operation.TaskId}, {operation.AssignmentId}, {command.ActorId},
                        {capture.RevisionId}, {batch.SourceDeviceRegistrationId}, {operation.SourceDeviceId}, {operation.SnapshotId},
                        {capture.TimeAnchorId}, {capture.Round}, {operation.OriginId}, {capture.CaptureOriginId}, {capture.ClientResultId},
                        {capture.Purpose}, {capture.ChecksumSha256}, {capture.CapturedAt}, {capture.Latitude}, {capture.Longitude},
                        {capture.AccuracyMeters}, {capture.MediaType}, {capture.SizeBytes}, {hash}, {batch.ReceivedAt})
                    """, token);
            }

            items.Add(new(operation.OriginId, operation.Kind, replay ? "REPLAYED" : "COMMITTED", null,
                operation.EffectId, sourceId, true, batch.ReceivedAt, "CLAIMED", "UNKNOWN", null, null, null,
                new { capture.CaptureOriginId, capture.ClientResultId }));
        }

        return items.ToArray();
    }
}
