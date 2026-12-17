using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Processing;
using RoadGuardSystem.BusinessObjects.Processing.Worker;
using RoadGuardSystem.Repositories.Processing;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Implementations.Processing;

/// <summary>SQL boundary for per-video REAL transport; network and model calls stay outside transactions.</summary>
public sealed partial class AiVideoWorkRepository(RoadGuardDbContext db) : IAiVideoWorkRepository
{
    public async Task<AiVideoSource?> NextSourceAsync(string logicalConfigurationIdentity, CancellationToken ct,
        IReadOnlySet<Guid>? excludedDatasetIds = null, string? expandedFrameIdentity = null, DateTimeOffset? now = null,
        IReadOnlySet<AiVideoSourceIdentity>? excludedSources = null)
    {
        // Only explicit post-submission intents are eligible; enabling this worker never sweeps historical data.
        var intents = db.OutboxMessages.AsNoTracking().Where(x => x.MessageType == SurveyVideoGpsChecks.IntentType || x.MessageType == SurveyVideoGpsChecks.RecheckIntentType);
        var currentTime = now ?? DateTimeOffset.UtcNow;
        if (excludedDatasetIds is { Count: > 0 })
        {
            var excluded = excludedDatasetIds.ToArray();
            intents = intents.Where(x => x.CorrelationId == null || !excluded.Contains(x.CorrelationId.Value));
        }
        var eligible = await intents.OrderBy(x => x.OccurredAtUtc)
            .Select(x => new
            {
                x.CorrelationId,
                x.MessageType,
                RecheckPayload = x.MessageType == SurveyVideoGpsChecks.RecheckIntentType ? x.PayloadJson : null
            }).ToListAsync(ct);
        foreach (var dataset in eligible.Where(x => x.CorrelationId.HasValue).GroupBy(x => x.CorrelationId!.Value))
        {
            var datasetId = dataset.Key;
            var automatic = dataset.Any(x => x.MessageType == SurveyVideoGpsChecks.IntentType);
            var rechecks = dataset.Where(x => x.MessageType == SurveyVideoGpsChecks.RecheckIntentType)
                .Select(x => SurveyVideoGpsChecks.RecheckVideoId(x.RecheckPayload!)).ToHashSet();
            var row = await (from data in db.SurveyDataVersions.AsNoTracking()
                             join survey in db.Surveys.AsNoTracking() on data.SurveyId equals survey.Id
                             where data.Id == datasetId && data.Status == SurveyDataVersionStatus.ServerConfirmed && data.IntegrityStatus == SurveyDataIntegrityStatus.Passed
                             select new { data.SourceManifest, survey.ProjectId }).SingleOrDefaultAsync(ct);
            if (row is null) continue;
            var checks = await SurveyVideoGpsChecks.ReadAsync(db, datasetId, ct);
            foreach (var fileId in VideoIds(row.SourceManifest))
            {
                if (excludedSources?.Contains(new(datasetId, fileId)) == true) continue;
                var recheck = rechecks.Contains(fileId);
                if (!automatic && !recheck) continue;
                var check = checks.GetValueOrDefault(fileId);
                if (check?.Status is "SUPPLEMENT_REQUIRED" or "SYSTEM_ERROR" || check?.RetryAt > currentTime) continue;
                var config = recheck ? AiVideoGpsRecheckIdentity.For(logicalConfigurationIdentity) : logicalConfigurationIdentity;
                var expanded = recheck && expandedFrameIdentity is not null
                    ? AiVideoGpsRecheckIdentity.For(expandedFrameIdentity) : expandedFrameIdentity;
                // The durable job with the old frame budget stays in history. Only its frame-limit failure can be redispatched.
                if (await db.AiVideoWorkItems.AsNoTracking().AnyAsync(x => x.DatasetId == datasetId && x.SourceVideoFileId == fileId &&
                    (x.LogicalConfigurationIdentity == expanded ||
                     x.LogicalConfigurationIdentity == config &&
                     (expanded == null || x.State != AiVideoWorkState.TerminalFailed || x.ErrorCode != "FRAME_LIMIT_EXCEEDED")), ct)) continue;
                var rejectedKey = RejectedKey(datasetId, fileId, config);
                if (await db.OutboxMessages.AsNoTracking().AnyAsync(x => x.MessageType == "ai.real.source_rejected.v1" && x.PayloadJson == rejectedKey, ct)) continue;
                var source = await SourceAsync(datasetId, row.ProjectId, fileId, ct);
                if (source is not null) return source with { GpsCheckAttempt = check?.Attempt ?? 0, ExplicitGpsRecheck = recheck };
            }
        }
        return null;
    }

    public async Task RecordSourceFailureAsync(AiVideoSource source, string logicalConfigurationIdentity, string errorCode, CancellationToken ct)
    {
        if (errorCode is not ("SOURCE_CHECKSUM_MISMATCH" or "VIDEO_METADATA_INVALID")) throw new ArgumentException("Not a permanent source rejection.", nameof(errorCode));
        // Durable source quarantine is separate from attempt failures: malformed media cannot form a valid admission.
        var key = RejectedKey(source.DatasetId, source.FileId, logicalConfigurationIdentity);
        db.OutboxMessages.Add(RoadGuardSystem.BusinessObjects.Messaging.OutboxMessage.Create(Guid.NewGuid(), "ai.real.source_rejected.v1", DateTimeOffset.UtcNow, source.DatasetId, key));
        await db.SaveChangesAsync(ct);
    }

    public Task<Guid> PrepareAsync(AiVideoSource source, AiPreparedVideo p, IReadOnlyDictionary<string, string> classMap, CancellationToken ct)
        => RunTransactionAsync(IsolationLevel.Serializable, repo => repo.PrepareCoreAsync(source, p, classMap, ct), ct);

    public Task RecordGpsFailureAsync(AiVideoSource source, string reason, bool supplementRequired,
        DateTimeOffset now, TimeSpan retryDelay, CancellationToken ct)
        => RunTransactionAsync(IsolationLevel.Serializable,
            repo => repo.RecordGpsFailureCoreAsync(source, reason, supplementRequired, now, retryDelay, ct), ct);

    private async Task<bool> RecordGpsFailureCoreAsync(AiVideoSource source, string reason, bool supplementRequired,
        DateTimeOffset now, TimeSpan retryDelay, CancellationToken ct)
    {
        await SurveyVideoGpsChecks.LockDatasetAsync(db, source.DatasetId, ct);
        await ConfirmSourceAsync(source, ct);
        var check = (await SurveyVideoGpsChecks.ReadAsync(db, source.DatasetId, ct)).GetValueOrDefault(source.FileId);
        if ((check?.Attempt ?? 0) != source.GpsCheckAttempt || check?.Status is "SUPPLEMENT_REQUIRED" or "SYSTEM_ERROR")
            return false;
        var attempt = source.GpsCheckAttempt + 1;
        var failures = (check?.Failures ?? 0) + 1;
        var status = supplementRequired ? "SUPPLEMENT_REQUIRED" : failures >= 3 ? "SYSTEM_ERROR" : "SYSTEM_RETRY";
        SurveyVideoGpsChecks.Record(db, source.DatasetId, now, new(source.FileId, attempt, status, reason, source.Sha256,
            RetryAt: status == "SYSTEM_RETRY" ? now.Add(retryDelay) : null, Failures: failures));
        return true;
    }

    private async Task<Guid> PrepareCoreAsync(AiVideoSource source, AiPreparedVideo p, IReadOnlyDictionary<string, string> classMap, CancellationToken ct)
    {
        await SurveyVideoGpsChecks.LockDatasetAsync(db, source.DatasetId, ct);
        await ConfirmSourceAsync(source, ct);
        await CheckMapAsync(p.ModelVersionId, classMap, ct);
        var prior = await db.Set<AiVideoWorkItem>().SingleOrDefaultAsync(x => x.DatasetId == source.DatasetId && x.SourceVideoFileId == source.FileId && x.LogicalConfigurationIdentity == p.LogicalConfigurationIdentity, ct);
        if (prior is not null) return prior.Id;
        using var admission = JsonDocument.Parse(p.AdmissionJson);
        var a = admission.RootElement;
        if (a.GetProperty("projectId").GetGuid() != source.ProjectId || a.GetProperty("datasetId").GetGuid() != source.DatasetId ||
            a.GetProperty("sourceVideoFileId").GetGuid() != source.FileId || a.GetProperty("jobId").GetGuid() != p.JobId ||
            a.GetProperty("attemptId").GetGuid() != p.AttemptId || a.GetProperty("modelVersionId").GetGuid() != p.ModelVersionId ||
            a.GetProperty("inputSha256").GetString() != source.Sha256 || a.GetProperty("inputBytes").GetInt64() != source.Bytes ||
            a.GetProperty("manifestHash").GetString() != p.ManifestHash || Hash(p.ManifestJson) != p.ManifestHash)
            throw new InvalidOperationException("Prepared identity mismatch.");
        var check = (await SurveyVideoGpsChecks.ReadAsync(db, source.DatasetId, ct)).GetValueOrDefault(source.FileId);
        if ((check?.Attempt ?? 0) != source.GpsCheckAttempt || check?.Status is "SUPPLEMENT_REQUIRED" or "SYSTEM_ERROR")
            return Guid.Empty;
        var now = DateTimeOffset.UtcNow;
        if (p.GpsProof is { } proof)
        {
            if (proof.StartMs < 0 || proof.EndMs <= proof.StartMs || proof.EndMs > a.GetProperty("inputDurationMs").GetInt32() ||
                !a.TryGetProperty("telemetryInput", out var telemetry) || telemetry.GetProperty("outcome").GetString() != "EXTRACTED_VALID" ||
                telemetry.GetProperty("sha256").GetString() != proof.SrtSha256 || telemetry.GetProperty("bytes").GetInt64() != proof.SrtBytes)
                throw new InvalidOperationException("Prepared GPS proof mismatch.");
            using var manifest = JsonDocument.Parse(p.ManifestJson);
            await ConfirmPairedGpsSourceAsync(source, manifest.RootElement, telemetry, ct);
            SurveyVideoGpsChecks.Record(db, source.DatasetId, now, new(source.FileId, source.GpsCheckAttempt + 1,
                "PASSED", null, source.Sha256, proof));
        }
        else if (source.ExplicitGpsRecheck || SurveyVideoGpsChecks.RequiresCheck(await SurveyVideoGpsChecks.ReadIntentsAsync(db, source.DatasetId, ct)))
            throw new InvalidOperationException("Prepared GPS proof is required.");
        var blockNo = (await db.ProcessingBlocks.Where(x => x.SurveyDataVersionId == source.DatasetId).MaxAsync(x => (int?)x.BlockNo, ct) ?? 0) + 1;
        var block = ProcessingBlock.Create(Guid.NewGuid(), source.DatasetId, blockNo, JsonSerializer.Serialize(new { sourceVideoFileId = source.FileId }));
        var job = ProcessingJob.CreateQueued(p.JobId, block.Id, p.ModelVersionId, source.ProjectId, p.ManifestHash, p.ManifestJson, "REAL");
        var attempt = ProcessingAttempt.Create(p.AttemptId, job.Id, 1, now, null, null, null);
        var work = AiVideoWorkItem.Create(Guid.NewGuid(), source.DatasetId, source.FileId, source.ProjectId, job.Id, attempt.Id,
            p.LogicalConfigurationIdentity, p.AdmissionJson, now);
        db.ProcessingBlocks.Add(block); db.ProcessingJobs.Add(job); db.ProcessingAttempts.Add(attempt); db.Set<AiVideoWorkItem>().Add(work);
        return work.Id;
    }

    private async Task ConfirmPairedGpsSourceAsync(AiVideoSource source, JsonElement manifest, JsonElement input,
        CancellationToken ct)
    {
        if (!input.TryGetProperty("source", out var kind) || kind.GetString() != "PAIRED_SRT") return;
        var expected = manifest.GetProperty("pairedTelemetry");
        var paired = await ReadPairedGpsSourceAsync(source, ct);
        if (paired is null || paired.File.FileId != expected.GetProperty("fileId").GetGuid() ||
            paired.File.Sha256 != expected.GetProperty("sha256").GetString() ||
            paired.File.Bytes != expected.GetProperty("bytes").GetInt64() ||
            paired.OffsetMs != expected.GetProperty("offsetMs").GetInt64())
            throw new InvalidOperationException("Paired telemetry provenance changed.");
    }

    private async Task ConfirmSourceAsync(AiVideoSource source, CancellationToken ct)
    {
        var current = await SourceAsync(source.DatasetId, source.ProjectId, source.FileId, ct);
        if (current is null || current.OwnerId != source.OwnerId || current.ObjectKey != source.ObjectKey ||
            current.Sha256 != source.Sha256 || current.Bytes != source.Bytes ||
            source.ScopeManifest is not null && source.ScopeManifest != current.ScopeManifest ||
            source.SourceVideoVersion is not null && source.SourceVideoVersion != current.SourceVideoVersion)
            throw new InvalidOperationException("Source scope changed.");
    }

    public async Task<AiVideoWorkItem?> ClaimAsync(string owner, DateTimeOffset now, TimeSpan lease, CancellationToken ct)
    {
        var work = await RunTransactionAsync(IsolationLevel.ReadCommitted, repo => repo.ClaimCoreAsync(owner, now, lease, ct), ct);
        // Preserve the repository's tracked lease API without sharing retry-attempt trackers.
        if (work is null) return null;
        var tracked = db.AiVideoWorkItems.Local.SingleOrDefault(x => x.Id == work.Id);
        if (tracked is null) { db.Attach(work); return work; }
        if (db.Entry(tracked).State != EntityState.Unchanged)
            throw new InvalidOperationException("Cannot replace a locally modified lease.");
        db.Entry(tracked).CurrentValues.SetValues(work);
        db.Entry(tracked).State = EntityState.Unchanged;
        return tracked;
    }

    private async Task<AiVideoWorkItem?> ClaimCoreAsync(string owner, DateTimeOffset now, TimeSpan lease, CancellationToken ct)
    {
        if (lease <= TimeSpan.Zero || lease > TimeSpan.FromHours(1)) throw new ArgumentOutOfRangeException(nameof(lease));
        var work = await db.Set<AiVideoWorkItem>().FromSqlInterpolated($"SELECT TOP (1) * FROM [AiVideoWorkItems] WITH (UPDLOCK, READPAST, ROWLOCK) WHERE [State] IN (1,2,3,4) AND [NextPollAt] <= {now} AND ([LeaseUntil] IS NULL OR [LeaseUntil] <= {now}) ORDER BY [NextPollAt], [CreatedAt], [Id]")
            .SingleOrDefaultAsync(ct);
        if (work is not null) work.AcquireLease(owner, now, now.Add(lease));
        return work;
    }

    public async Task<AiVideoSource> ReadSourceAsync(AiVideoWorkItem work, CancellationToken ct)
        => await SourceAsync(work.DatasetId, work.ProjectId, work.SourceVideoFileId, ct, work.State == AiVideoWorkState.Ingested)
            ?? throw new InvalidOperationException("Source is no longer verified.");

    public Task<AiPairedTelemetryFile?> ReadPairedGpsSourceAsync(AiVideoSource source, CancellationToken ct)
        => new AiVideoTelemetryRepository(db, TimeProvider.System)
            .ReadPairedAsync(source.DatasetId, source.ProjectId, source.FileId, source.OwnerId, ct);

    public async Task<AiVideoGpsProof?> ReadGpsProofAsync(AiVideoWorkItem work, string sourceSha256, CancellationToken ct)
    {
        var checks = await SurveyVideoGpsChecks.ReadAsync(db, work.DatasetId, ct);
        var check = checks.GetValueOrDefault(work.SourceVideoFileId);
        return check is { Status: "PASSED" } && check.SourceSha256 == sourceSha256 ? check.Proof : null;
    }

    public Task ChangeAsync(Guid id, string owner, Guid attemptId, AiVideoWorkState? state, string? errorCode, DateTimeOffset now, DateTimeOffset nextPoll, CancellationToken ct)
        => RunTransactionAsync(IsolationLevel.ReadCommitted, async repo => { await repo.ChangeCoreAsync(id, owner, attemptId, state, errorCode, now, nextPoll, ct); return true; }, ct);

    private async Task ChangeCoreAsync(Guid id, string owner, Guid attemptId, AiVideoWorkState? state, string? errorCode, DateTimeOffset now, DateTimeOffset nextPoll, CancellationToken ct)
    {
        var jobId = await WorkJobIdAsync(id, ct);
        var (job, work) = await LockJobAndWorkAsync(jobId, id, ct);
        CheckLease(work, owner, attemptId, now);
        var currentAttempt = await db.ProcessingAttempts.Where(x => x.ProcessingJobId == job.Id).OrderByDescending(x => x.AttemptNo).FirstAsync(ct);
        if (job.Mode != "REAL" || job.ProjectId != work.ProjectId || currentAttempt.Id != attemptId || currentAttempt.EndedAt is not null ||
            job.Status is not (ProcessingJobStatus.Queued or ProcessingJobStatus.Running) || job.StartedAt > now)
            throw new InvalidOperationException("Stale job attempt.");
        if (state is AiVideoWorkState.RetryableFailed or AiVideoWorkState.TerminalFailed &&
            (string.IsNullOrEmpty(errorCode) || errorCode.Length > 80 || errorCode.Any(c => c is not (>= 'A' and <= 'Z' or >= '0' and <= '9' or '_'))))
            throw new ArgumentException("A safe failure code is required.", nameof(errorCode));
        if (state is { } target) work.Transition(owner, attemptId, target, now, nextPoll, errorCode);
        if (state is AiVideoWorkState.Running or AiVideoWorkState.RetryableFailed or AiVideoWorkState.TerminalFailed or AiVideoWorkState.Cancelled)
        {
            job.ApplyRealWorkerState(state switch
            {
                AiVideoWorkState.Running => ProcessingJobStatus.Running,
                AiVideoWorkState.RetryableFailed => ProcessingJobStatus.RetryableFailure,
                AiVideoWorkState.TerminalFailed => ProcessingJobStatus.DataFailure,
                _ => ProcessingJobStatus.Cancelled
            }, now, errorCode);
        }
        if (work.State is AiVideoWorkState.Pending or AiVideoWorkState.Admitted or AiVideoWorkState.Running or AiVideoWorkState.ArtifactsReady)
            work.ReleaseLease(owner, attemptId, now, nextPoll);
        if (state is AiVideoWorkState.RetryableFailed or AiVideoWorkState.TerminalFailed or AiVideoWorkState.Cancelled)
            db.AiVideoAttemptOutcomes.Add(AiVideoAttemptOutcome.Create(attemptId, work.Id, job.Id,
                work.State, work.ErrorCode, Hash(work.AdmissionJson), now));
    }

    public Task CompleteAsync(Guid id, string owner, Guid attemptId, IReadOnlyList<AiRegisteredArtifact> artifacts,
        IReadOnlyList<AiProposedDetection> detections, IReadOnlyDictionary<string, string> classMap, DateTimeOffset now, CancellationToken ct)
        => RunTransactionAsync(IsolationLevel.Serializable, async repo => { await repo.CompleteCoreAsync(id, owner, attemptId, artifacts, detections, classMap, now, ct); return true; }, ct);

    private async Task CompleteCoreAsync(Guid id, string owner, Guid attemptId, IReadOnlyList<AiRegisteredArtifact> artifacts,
        IReadOnlyList<AiProposedDetection> detections, IReadOnlyDictionary<string, string> classMap, DateTimeOffset now, CancellationToken ct)
    {
        var jobId = await WorkJobIdAsync(id, ct);
        var (job, work) = await LockJobAndWorkAsync(jobId, id, ct);
        CheckLease(work, owner, attemptId, now);
        if (work.State != AiVideoWorkState.ArtifactsReady) throw new InvalidOperationException("Artifacts are not ready.");
        var currentAttempt = await db.ProcessingAttempts.Where(x => x.ProcessingJobId == job.Id).OrderByDescending(x => x.AttemptNo).FirstAsync(ct);
        if (job.Mode != "REAL" || job.ProjectId != work.ProjectId || currentAttempt.Id != attemptId || currentAttempt.EndedAt is not null ||
            job.Status is not (ProcessingJobStatus.Queued or ProcessingJobStatus.Running) || job.StartedAt > now)
            throw new InvalidOperationException("Stale REAL completion.");
        var source = await SourceAsync(work.DatasetId, work.ProjectId, work.SourceVideoFileId, ct)
            ?? throw new InvalidOperationException("Source is no longer verified.");
        using var admission = JsonDocument.Parse(work.AdmissionJson);
        var a = admission.RootElement;
        using var manifest = JsonDocument.Parse(job.ManifestJson);
        if (a.GetProperty("projectId").GetGuid() != source.ProjectId || a.GetProperty("datasetId").GetGuid() != source.DatasetId ||
            a.GetProperty("sourceVideoFileId").GetGuid() != source.FileId || a.GetProperty("jobId").GetGuid() != job.Id ||
            a.GetProperty("attemptId").GetGuid() != attemptId || a.GetProperty("modelVersionId").GetGuid() != job.ModelVersionId ||
            a.GetProperty("inputSha256").GetString() != source.Sha256 || a.GetProperty("inputBytes").GetInt64() != source.Bytes ||
            a.GetProperty("manifestHash").GetString() != job.ManifestHash || Hash(job.ManifestJson) != job.ManifestHash ||
            manifest.RootElement.TryGetProperty("sourceVideoVersion", out var version) && version.GetString() != source.SourceVideoVersion)
            throw new InvalidOperationException("Completion source identity changed.");
        if (a.TryGetProperty("telemetryInput", out var telemetry))
            await ConfirmPairedGpsSourceAsync(source, manifest.RootElement, telemetry, ct);
        await CheckMapAsync(job.ModelVersionId, classMap, ct);
        if (artifacts.Count(x => x.Kind == "RAW_RESULT") != 1 || artifacts.Select(x => x.ArtifactId).Distinct().Count() != artifacts.Count || detections.Select(x => x.Id).Distinct().Count() != detections.Count)
            throw new InvalidOperationException("Invalid artifact inventory.");
        var frames = artifacts.Where(x => x.Kind == "FRAME").ToDictionary(x => x.ArtifactId);
        foreach (var d in detections)
            if (!frames.ContainsKey(d.FrameArtifactId) || !classMap.TryGetValue(d.SourceClass, out var type) || type != d.TypeCode)
                throw new InvalidOperationException("Unmapped proposal or frame.");
        var fileIds = new Dictionary<Guid, Guid>();
        foreach (var artifact in artifacts)
        {
            var proof = AiWorkerArtifact.Create(Guid.NewGuid(), work.Id, attemptId, artifact.ArtifactId.ToString("D"), artifact.Sha256, artifact.Bytes, artifact.Kind, artifact.Width, artifact.Height);
            // Private worker IDs never become public BE identities. The SQL mapping commits atomically.
            var fileId = Guid.NewGuid(); fileIds.Add(artifact.ArtifactId, fileId);
            db.Files.Add(StoredFile.Create(fileId, artifact.ObjectKey, fileId.ToString("D"), artifact.MediaType, artifact.Bytes, artifact.Sha256, null, now, null));
            proof.MarkRegistered(fileId); db.Set<AiWorkerArtifact>().Add(proof);
        }
        foreach (var d in detections)
        {
            var payload = System.Text.Json.Nodes.JsonNode.Parse(d.PayloadJson)?.AsObject() ?? throw new InvalidOperationException("Invalid proposal payload.");
            payload["frameFileId"] = fileIds[d.FrameArtifactId];
            payload["sourceVideoFileId"] = work.SourceVideoFileId;
            payload["sourceClass"] = d.SourceClass;
            payload["workItemId"] = work.Id;
            payload["attemptId"] = attemptId;
            payload["groundLocationStatus"] = "NOT_MEASURED";
            if (source.Drone is { } pin && payload["droneSectionVersionId"] is { } route &&
                payload["droneSegmentId"] is { } segment)
            {
                using var scopes = JsonDocument.Parse(source.ScopeManifest!);
                var section = route.GetValue<Guid>();
                var segmentId = segment.GetValue<Guid>();
                var origin = manifest.RootElement.GetProperty("drone");
                if (origin.GetProperty("MissionId").GetGuid() != pin.MissionId || origin.GetProperty("ClipId").GetGuid() != pin.ClipId ||
                    origin.GetProperty("LegId").GetGuid() != pin.LegId || origin.GetProperty("Generation").GetInt32() != pin.Generation ||
                    !scopes.RootElement.EnumerateArray().Any(s => s.GetProperty("routeVersionId").GetGuid() == section &&
                        s.GetProperty("segmentIds").EnumerateArray().Any(i => i.GetGuid() == segmentId)))
                    throw new InvalidDataException("DRONE_FRAME_SCOPE_INVALID");
                _frames.Add(new(source.ProjectId, pin.MissionId, d.Id, section, fileIds[d.FrameArtifactId], frames[d.FrameArtifactId].Sha256));
            }
            db.AIDetections.Add(AIDetection.Create(d.Id, job.Id, job.ModelVersionId, null, null, d.TypeCode, d.Confidence, null, null, payload.ToJsonString()));
        }
        job.Complete(now); work.Transition(owner, attemptId, AiVideoWorkState.Ingested, now);
        db.AiVideoAttemptOutcomes.Add(AiVideoAttemptOutcome.Create(attemptId, work.Id, job.Id,
            AiVideoWorkState.Ingested, null, Hash(work.AdmissionJson), now));
    }

    private sealed record MissionFrame(Guid ProjectId, Guid MissionId, Guid CandidateId, Guid RouteVersionId, Guid FrameFileId, string FrameFileVersion);
    private readonly List<MissionFrame> _frames = [];

    private async Task PublishFramesAsync(CancellationToken ct)
    {
        if (_frames.Count == 0) return;
        var rows = JsonSerializer.Serialize(_frames);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.AiMissionFrames(ProjectId,MissionId,CandidateId,SourceId,RouteVersionId,FrameFileId,EvidenceId,FrameFileVersion)
            SELECT ProjectId,MissionId,CandidateId,NEWID(),RouteVersionId,FrameFileId,NEWID(),FrameFileVersion
            FROM OPENJSON({rows}) WITH (
                ProjectId uniqueidentifier, MissionId uniqueidentifier, CandidateId uniqueidentifier,
                RouteVersionId uniqueidentifier, FrameFileId uniqueidentifier, FrameFileVersion nvarchar(128))
            """, ct);
    }

    internal async Task<AiVideoSource?> SourceAsync(Guid datasetId, Guid projectId, Guid fileId, CancellationToken ct, bool historical = false)
    {
        var row = await (from data in db.SurveyDataVersions.AsNoTracking()
                         join survey in db.Surveys.AsNoTracking() on data.SurveyId equals survey.Id
                         join scope in db.FileScopes.AsNoTracking() on projectId equals scope.ProjectId
                         join file in db.Files.AsNoTracking() on scope.FileId equals file.Id
                         join upload in db.UploadSessions.AsNoTracking() on file.Id equals upload.FileId
                         where data.Id == datasetId && survey.ProjectId == projectId && data.Status == SurveyDataVersionStatus.ServerConfirmed && data.IntegrityStatus == SurveyDataIntegrityStatus.Passed &&
                             file.Id == fileId && scope.Purpose == "SURVEY_VIDEO" && scope.TargetId == survey.SurveyRequestId && upload.Status == UploadSessionStatus.Verified &&
                             scope.OwnerUserId == upload.OwnerUserId && upload.OwnerUserId == file.UploadedByUserId && upload.Purpose == scope.Purpose &&
                             upload.ExpectedChecksumSha256 == file.Checksum && upload.ExpectedSizeBytes == file.SizeBytes && upload.MediaType == file.MimeType &&
                             upload.ObjectKey == file.StorageUri
                         select new { data.SourceManifest, data.ScopeManifest, File = file, scope.OwnerUserId, upload.RowVersion }).SingleOrDefaultAsync(ct);
        if (row is null) return await DroneAiSource.ReadAsync(db, datasetId, projectId, fileId, ct, historical);
        if (!ManifestMatches(row.SourceManifest, fileId, row.File.Checksum, row.File.SizeBytes)) return null;
        return new(datasetId, projectId, fileId, row.OwnerUserId, row.File.StorageUri, row.File.Checksum, row.File.SizeBytes, row.ScopeManifest, Convert.ToBase64String(row.RowVersion));
    }

    private Task<Guid> WorkJobIdAsync(Guid id, CancellationToken ct)
        => db.Set<AiVideoWorkItem>().AsNoTracking().Where(x => x.Id == id).Select(x => x.ProcessingJobId).SingleAsync(ct);

    private async Task<(ProcessingJob Job, AiVideoWorkItem Work)> LockJobAndWorkAsync(Guid jobId, Guid id, CancellationToken ct)
    {
        // Match retry's job -> ledger order. Reload already tracked objects under
        // these locks so a long-lived scope cannot reuse stale lease/state values.
        var job = await db.ProcessingJobs.FromSqlInterpolated($"SELECT * FROM [ProcessingJobs] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={jobId}").SingleAsync(ct);
        await db.Entry(job).ReloadAsync(ct);
        var work = await db.Set<AiVideoWorkItem>().FromSqlInterpolated($"SELECT * FROM [AiVideoWorkItems] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={id}").SingleAsync(ct);
        await db.Entry(work).ReloadAsync(ct);
        if (work.ProcessingJobId != job.Id) throw new InvalidOperationException("Work job identity changed.");
        return (job, work);
    }

    private static void CheckLease(AiVideoWorkItem work, string owner, Guid attemptId, DateTimeOffset now)
    {
        if (work.CurrentAttemptId != attemptId || work.LeaseOwner != owner || work.LeaseUntil is null || work.LeaseUntil <= now || now < work.UpdatedAt)
            throw new InvalidOperationException("Expired lease, stale attempt, or incorrect lease owner.");
    }

    private async Task CheckMapAsync(Guid modelId, IReadOnlyDictionary<string, string> map, CancellationToken ct)
    {
        string[] labels = ["alligator crack", "longitudinal crack", "oblique crack", "pothole", "repair", "transverse crack"];
        if (map.Count != 6 || labels.Any(x => !map.ContainsKey(x)) || map.Values.Distinct(StringComparer.Ordinal).Count() != 6 ||
            !await db.AIModelVersions.AsNoTracking().AnyAsync(x => x.Id == modelId && x.Status == AIModelVersionStatus.Released, ct)) throw new InvalidOperationException("Released FT95 mapping is not ready.");
        var codes = map.Values.ToArray();
        if (await db.DefectTypes.AsNoTracking().CountAsync(x => codes.Contains(x.Code) && x.IsActive, ct) != 6) throw new InvalidOperationException("Active six-class catalog is not ready.");
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    internal static Guid[] VideoIds(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            return doc.RootElement.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object &&
                x.TryGetProperty("purpose", out var p) && p.ValueKind == JsonValueKind.String && p.GetString() == "SURVEY_VIDEO" &&
                x.TryGetProperty("fileId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var value) && value != Guid.Empty)
                .Select(x => x.GetProperty("fileId").GetGuid()).Distinct().ToArray();
        }
        catch (JsonException) { return []; }
    }
    private static bool ManifestMatches(string json, Guid fileId, string hash, long size)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
            return doc.RootElement.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.Object &&
                x.TryGetProperty("fileId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var value) && value == fileId &&
                x.TryGetProperty("purpose", out var p) && p.ValueKind == JsonValueKind.String && p.GetString() == "SURVEY_VIDEO" &&
                x.TryGetProperty("checksumSha256", out var h) && h.ValueKind == JsonValueKind.String && h.GetString() == hash &&
                x.TryGetProperty("sizeBytes", out var b) && b.ValueKind == JsonValueKind.Number && b.TryGetInt64(out var bytes) && bytes == size);
        }
        catch (JsonException) { return false; }
    }
    private static string RejectedKey(Guid datasetId, Guid fileId, string config)
        => JsonSerializer.Serialize(new { datasetId, sourceVideoFileId = fileId, configuration = config });
}
