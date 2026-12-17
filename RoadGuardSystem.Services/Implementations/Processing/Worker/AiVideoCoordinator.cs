using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using RoadGuardSystem.BusinessObjects.Processing.Worker;
using RoadGuardSystem.Repositories.Processing;
using RoadGuardSystem.Repositories.Storage;

namespace RoadGuardSystem.Services.Processing.Worker;

/// <summary>One bounded durable step per tick. SQL leases fence publication; no network operation runs inside a SQL transaction.</summary>
public sealed class AiVideoCoordinator : IDisposable
{
    private const string PairedExtractorVersion = "be-paired-srt-v1";
    private readonly IAiVideoWorkRepository _repository;
    private readonly IUploadObjectStorage _uploads;
    private readonly IAnh02ArtifactStore _artifacts;
    private readonly AiWorkerClient _client;
    private readonly IAiWorkerMediaProbe _probe;
    private readonly AiWorkerSettings _settings;
    private readonly Func<string, long> _availableSpoolBytes;
    private readonly TimeProvider _clock;
    private readonly RoadGuardSystem.Repositories.Projects.IGeometryWorkflowRepository? _geometry;
    private readonly AiVideoSrtExtractor? _srtExtractor;
    private readonly ILogger<AiVideoCoordinator>? _logger;
    private readonly AiVideoSourceCooldowns _sourceCooldowns;
    private static readonly Action<ILogger, Guid, string, Exception?> TelemetryWarning =
        LoggerMessage.Define<Guid, string>(LogLevel.Warning, new EventId(1, nameof(TelemetryWarning)),
            "error when get srt for source {VideoId} ({Outcome}).");
    private readonly SemaphoreSlim _gate = new(1, 1);
    public AiVideoCoordinator(IAiVideoWorkRepository repository, IUploadObjectStorage uploads, IAnh02ArtifactStore artifacts,
        AiWorkerClient client, IAiWorkerMediaProbe probe, AiWorkerRuntimeOptions options, TimeProvider? clock = null,
        RoadGuardSystem.Repositories.Projects.IGeometryWorkflowRepository? geometry = null,
        AiVideoSrtExtractor? srtExtractor = null, ILogger<AiVideoCoordinator>? logger = null,
        AiVideoSourceCooldowns? sourceCooldowns = null)
        : this(repository, uploads, artifacts, client, probe, options, clock, geometry, srtExtractor, logger, AvailableSpoolBytes, sourceCooldowns)
    {
    }

    internal AiVideoCoordinator(IAiVideoWorkRepository repository, IUploadObjectStorage uploads, IAnh02ArtifactStore artifacts,
        AiWorkerClient client, IAiWorkerMediaProbe probe, AiWorkerRuntimeOptions options, TimeProvider? clock,
        RoadGuardSystem.Repositories.Projects.IGeometryWorkflowRepository? geometry, AiVideoSrtExtractor? srtExtractor,
        ILogger<AiVideoCoordinator>? logger, Func<string, long> availableSpoolBytes,
        AiVideoSourceCooldowns? sourceCooldowns = null)
    {
        _repository = repository; _uploads = uploads; _artifacts = artifacts; _client = client; _probe = probe;
        _settings = options.Freeze(); _clock = clock ?? TimeProvider.System;
        _availableSpoolBytes = availableSpoolBytes;
        _geometry = geometry;
        _srtExtractor = srtExtractor;
        _logger = logger;
        _sourceCooldowns = sourceCooldowns ?? new AiVideoSourceCooldowns();
    }
    public bool Enabled => _settings.Enabled;
    public void Dispose() => _gate.Dispose();
    public string LogicalConfigurationIdentity => _settings.Identity;
    public async Task<bool> TickAsync(string owner, CancellationToken cancellationToken = default)
    {
        if (!_settings.Enabled) return false;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(_settings.OperationTimeout);
            var work = await _repository.ClaimAsync(owner, _clock.GetUtcNow(), _settings.LeaseDuration, deadline.Token);
            if (work is null)
            {
                var excludedDatasets = new HashSet<Guid>();
                var excludedSources = _sourceCooldowns.Deferred(_settings.Identity, _clock.GetUtcNow());
                var failures = 0;
                while (true)
                {
                    var source = await _repository.NextSourceAsync(_settings.Identity, deadline.Token, excludedDatasets, _settings.ExpandedFrameIdentity, _clock.GetUtcNow(), excludedSources);
                    if (source is null)
                    {
                        if (excludedDatasets.Count > 0) throw new AiVideoSourceNotReadyException();
                        return false;
                    }
                    var identity = new AiVideoSourceIdentity(source.DatasetId, source.FileId);
                    var stage = AiVideoSourceStage.PrepareGps;
                    try
                    {
                        AiPreparedVideo prepared;
                        try { prepared = await PrepareAsync(source, deadline.Token); }
                        catch (AiVideoSourceNotReadyException) { excludedDatasets.Add(source.DatasetId); continue; }
                        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                            exception is InvalidDataException or IOException or FileStorageException or HttpRequestException or TimeoutException or OperationCanceledException)
                        {
                            var reason = exception is InvalidDataException && exception.Message is
                                "NO_SUBTITLE_STREAM" or "INVALID_TELEMETRY" or "GPS_COVERAGE_GAP" or
                                "VIDEO_TIMELINE_UNAVAILABLE" or "VIDEO_METADATA_INVALID" or "SOURCE_CHECKSUM_MISMATCH" or
                                "PAIRED_TELEMETRY_PROVENANCE_INVALID" ? exception.Message : "EXTRACTION_FAILED";
                            var supplementRequired = reason is "NO_SUBTITLE_STREAM" or "INVALID_TELEMETRY" or "GPS_COVERAGE_GAP";
                            stage = AiVideoSourceStage.RecordGpsFailure;
                            await _repository.RecordGpsFailureAsync(source, reason, supplementRequired, _clock.GetUtcNow(), _settings.RetryDelay, cancellationToken);
                            return true;
                        }
                        stage = AiVideoSourceStage.CommitPreparation;
                        var preparedId = await _repository.PrepareAsync(source, prepared, _settings.ClassMap, deadline.Token);
                        _sourceCooldowns.Clear(_settings.Identity, identity);
                        if (preparedId == Guid.Empty) return true;
                        break;
                    }
                    catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is not OutOfMemoryException)
                    {
                        AiVideoWorkerDiagnostics.LogSourceFailure(_logger, source.DatasetId, source.FileId, stage, error);
                        _sourceCooldowns.Defer(_settings.Identity, identity, _clock.GetUtcNow(), _settings.RetryDelay);
                        excludedSources.Add(identity);
                        if (deadline.IsCancellationRequested || ++failures >= 16) return false;
                    }
                }
                work = await _repository.ClaimAsync(owner, _clock.GetUtcNow(), _settings.LeaseDuration, deadline.Token);
                if (work is null) return true;
            }
            try { await AdvanceAsync(work, owner, deadline.Token); }
            catch (AiWorkerHttpException e) when (e.Retryable) { await RescheduleAsync(work, owner, cancellationToken); }
            catch (AiWorkerHttpException e)
            {
                await FailAsync(work, owner, e.Code.Length <= 80 ? e.Code : "WORKER_DATA_FAILURE", false, cancellationToken);
            }
            catch (InvalidDataException) { await FailAsync(work, owner, "WORKER_CONTRACT_INVALID", false, cancellationToken); }
            catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            { await RescheduleAsync(work, owner, cancellationToken); }
            return true;
        }
        finally { _gate.Release(); }
    }
    private async Task<AiPreparedVideo> PrepareAsync(AiVideoSource source, CancellationToken ct)
    {
        // Do not freeze an immutable manifest until its review geometry is usable.
        // This readiness condition must leave the source eligible without media IO or quarantine.
        var geometries = new List<AiVideoGeometrySnapshot>();
        if (source.Drone is not null)
        {
            using var scopes = JsonDocument.Parse(source.ScopeManifest!);
            foreach (var scope in scopes.RootElement.EnumerateArray())
            {
                var single = source with { ScopeManifest = JsonSerializer.Serialize(new[] { scope }) };
                geometries.Add(await AiVideoGeometrySnapshot.CaptureAsync(single, _geometry, ct)
                    ?? throw new AiVideoSourceNotReadyException());
            }
        }
        var geometry = source.Drone is not null ? null : await AiVideoGeometrySnapshot.CaptureAsync(source, _geometry, ct)
            ?? throw new AiVideoSourceNotReadyException();
        CheckCapacity(source.Bytes + 2L * 1024 * 1024 * 1024);
        var pair = await ReadPairAsync(source, ct);
        var (metadata, srt) = await StageAndProbeAsync(source, ct, pair);
        if (srt is null) throw new InvalidDataException("EXTRACTION_FAILED");
        if (srt.Outcome is "UNSUPPORTED_STREAM" or "TELEMETRY_AMBIGUOUS")
            throw new InvalidDataException("INVALID_TELEMETRY");
        if (srt.Outcome != "EXTRACTED_VALID") throw new InvalidDataException(srt.Outcome);
        if (srt.CoverageFailure is { } failure) throw new InvalidDataException(failure);
        if (srt is not { Sha256: { } hash, Bytes: long bytes, VideoStartMs: int start, VideoEndMs: int end })
            throw new InvalidDataException("EXTRACTION_FAILED");
        const string contractVersion = AiWorkerWireContract.V2;
        var telemetryInput = new AiWorkerTelemetryInput(srt.Outcome, srt.StreamIndex, srt.ExtractorVersion, hash, bytes,
            pair is null ? null : "PAIRED_SRT");
        var proof = new AiVideoGpsProof(hash, bytes, start, end);
        var frameBudget = _settings.FrameBudget(metadata.DurationMs);
        var identity = frameBudget > _settings.MaxFrames ? _settings.ExpandedFrameIdentity! : _settings.Identity;
        if (source.ExplicitGpsRecheck) identity = AiVideoGpsRecheckIdentity.For(identity);
        var reservation = checked(source.Bytes + (long)frameBudget * ((long)metadata.Width * metadata.Height * 3 + 65536) + 64L * 1024 * 1024 + 2L * 1024 * 1024 * 1024);
        CheckCapacity(reservation);
        var manifestNode = JsonSerializer.SerializeToNode(new
        {
            contractVersion,
            datasetId = source.DatasetId,
            projectId = source.ProjectId,
            sourceVideoFileId = source.FileId,
            inputSha256 = source.Sha256,
            inputBytes = source.Bytes,
            sourceVideoVersion = source.SourceVideoVersion,
            geometry,
            inputWidth = metadata.Width,
            inputHeight = metadata.Height,
            inputDurationMs = metadata.DurationMs,
            modelVersionId = _settings.ModelVersionId,
            checkpointSha256 = _settings.CheckpointSha256,
            preprocessingVersion = _settings.PreprocessingVersion,
            configVersion = _settings.ConfigVersion,
            sampleFps = _settings.SampleFps,
            maxFrames = frameBudget,
            classMap = _settings.ClassMap,
            logicalConfigurationIdentity = identity
        })!.AsObject();
        if (source.Drone is { } pin)
            manifestNode["drone"] = JsonSerializer.SerializeToNode(new
            {
                pin.MissionId,
                pin.ClipId,
                pin.LegId,
                pin.Generation,
                geometries
            });
        manifestNode["telemetryInput"] = JsonSerializer.SerializeToNode(telemetryInput, AiWorkerWireContract.JsonOptions);
        if (pair is not null)
            manifestNode["pairedTelemetry"] = JsonSerializer.SerializeToNode(new
            {
                fileId = pair.File.FileId,
                sha256 = pair.File.Sha256,
                bytes = pair.File.Bytes,
                offsetMs = pair.OffsetMs
            });
        else if (end < metadata.DurationMs) manifestNode["embeddedTelemetryEndMs"] = end;
        var manifest = manifestNode.ToJsonString();
        var manifestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        var admission = new AiWorkerAdmission(contractVersion, source.ProjectId, Guid.NewGuid(), Guid.NewGuid(), source.DatasetId, source.FileId,
            manifestHash, _settings.ModelVersionId, _settings.CheckpointSha256, _settings.PreprocessingVersion, _settings.ConfigVersion, source.Sha256, source.Bytes,
            metadata.Width, metadata.Height, metadata.DurationMs, _settings.SampleFps, frameBudget, telemetryInput);
        AiWorkerWireContract.Validate(admission);
        return new(admission.JobId, admission.AttemptId, admission.ModelVersionId, identity,
            JsonSerializer.Serialize(admission, AiWorkerWireContract.JsonOptions), manifest, manifestHash, proof);
    }
    private async Task AdvanceAsync(AiVideoWorkItem work, string owner, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(work.AdmissionJson);
        var admission = AiWorkerWireContract.ParseAdmission(document.RootElement);
        var identity = work.LogicalConfigurationIdentity;
        var budgetMatches = (identity == _settings.Identity || identity == AiVideoGpsRecheckIdentity.For(_settings.Identity)) &&
            admission.MaxFrames == _settings.MaxFrames ||
            _settings.ExpandedFrameIdentity is { } expanded &&
            (identity == expanded || identity == AiVideoGpsRecheckIdentity.For(expanded)) && admission.MaxFrames > _settings.MaxFrames &&
            admission.MaxFrames == _settings.FrameBudget(admission.InputDurationMs);
        if (!budgetMatches || admission.ModelVersionId != _settings.ModelVersionId ||
            admission.CheckpointSha256 != _settings.CheckpointSha256 || admission.PreprocessingVersion != _settings.PreprocessingVersion ||
            admission.ConfigVersion != _settings.ConfigVersion || admission.SampleFps != _settings.SampleFps ||
            admission.ProjectId != work.ProjectId || admission.DatasetId != work.DatasetId || admission.SourceVideoFileId != work.SourceVideoFileId ||
            admission.JobId != work.ProcessingJobId || admission.AttemptId != work.CurrentAttemptId)
        { await FailAsync(work, owner, "CONFIGURATION_IDENTITY_MISMATCH", false, ct); return; }
        if (work.State == AiVideoWorkState.ArtifactsReady)
        {
            var proof = await _repository.ReadGpsProofAsync(work, admission.InputSha256, ct);
            if (!MatchesGpsProof(admission, proof))
            {
                await FailAsync(work, owner, "GPS_PREFLIGHT_REQUIRED", false, ct);
                return;
            }
            await IngestAsync(work, admission, proof, owner, ct);
            return;
        }
        AiWorkerStatus status;
        if (work.State == AiVideoWorkState.Pending)
        {
            var proof = await _repository.ReadGpsProofAsync(work, admission.InputSha256, ct);
            if (!MatchesGpsProof(admission, proof))
            {
                await FailAsync(work, owner, "GPS_PREFLIGHT_REQUIRED", false, ct);
                return;
            }
            status = await _client.AdmitAsync(admission, ct);
            if (status.State == "AWAITING_INPUT")
            {
                var source = await _repository.ReadSourceAsync(work, ct);
                if (source.ProjectId != admission.ProjectId || source.DatasetId != admission.DatasetId || source.FileId != admission.SourceVideoFileId ||
                    source.Bytes != admission.InputBytes || source.Sha256 != admission.InputSha256)
                    throw new InvalidDataException("SOURCE_IDENTITY_MISMATCH");
                if (await DeliverTelemetryAsync(work, admission, source, owner, ct) is not { } delivered) return;
                status = delivered;
                if (status.State == "AWAITING_INPUT")
                {
                    await using var input = await _uploads.OpenReadAsync(source.ObjectKey, ct);
                    status = await _client.UploadInputAsync(admission, input, ct);
                }
            }
            if (await TerminalStatusAsync(work, owner, status, ct)) return;
            if (status.State == "AWAITING_INPUT") throw new InvalidDataException("INVALID_WORKER_INPUT_STATE");
            await ChangeAsync(work, owner, AiVideoWorkState.Admitted, null, _settings.PollInterval, ct); return;
        }
        status = await _client.GetStatusAsync(work.CurrentAttemptId, ct);
        if (await TerminalStatusAsync(work, owner, status, ct)) return;
        if (status.State == "COMPLETED") await ChangeAsync(work, owner, AiVideoWorkState.ArtifactsReady, null, TimeSpan.Zero, ct);
        else if (status.State == "RUNNING" && work.State == AiVideoWorkState.Admitted) await ChangeAsync(work, owner, AiVideoWorkState.Running, null, _settings.PollInterval, ct);
        else await ChangeAsync(work, owner, null, null, _settings.PollInterval, ct);
    }
    private static bool MatchesGpsProof(AiWorkerAdmission admission,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] AiVideoGpsProof? proof) =>
        proof is not null && admission.TelemetryInput is { Outcome: "EXTRACTED_VALID" } input &&
        input.Sha256 == proof.SrtSha256 && input.Bytes == proof.SrtBytes;
    private async Task<bool> TerminalStatusAsync(AiVideoWorkItem work, string owner, AiWorkerStatus status, CancellationToken ct)
    {
        if (status.State == "CANCELLED") { await ChangeAsync(work, owner, AiVideoWorkState.Cancelled, null, TimeSpan.Zero, ct); return true; }
        if (status.State is "FAILED" or "INTERRUPTED")
        {
            var code = status.ErrorCode is { Length: <= 80 } ? status.ErrorCode : status.State == "INTERRUPTED" ? "INTERRUPTED" : "WORKER_DATA_FAILURE";
            var retryable = status.State == "INTERRUPTED" || code is "INPUT_TIMEOUT" or "MEDIA_TIMEOUT" or "ATTEMPT_TIMEOUT" or "WORKER_UNAVAILABLE"
                or "TELEMETRY_INPUT_REQUIRED" or "TELEMETRY_INPUT_MISSING" or "TELEMETRY_INPUT_MISMATCH"
                or "TELEMETRY_INPUT_UNREADABLE" or "TELEMETRY_TIMELINE_INVALID";
            await FailAsync(work, owner, code, retryable, ct); return true;
        }
        return false;
    }
    private async Task IngestAsync(AiVideoWorkItem work, AiWorkerAdmission admission, AiVideoGpsProof proof, string owner, CancellationToken ct)
    {
        var result = await _client.GetResultAsync(admission, ct);
        await using var telemetry = new MemoryStream();
        if (!await ValidateResultTelemetryAsync(admission, result, proof, telemetry, ct))
        {
            await FailAsync(work, owner, "TELEMETRY_RESULT_INVALID", true, ct);
            return;
        }
        var inventory = result.FrameArtifacts.Select(a => (Artifact: a, Kind: "FRAME"))
            .Append((result.RawArtifact, "RAW_RESULT"))
            .Concat(result.Telemetry is { Source: "EMBEDDED", SrtArtifact: { } srt } ? [(srt, "TELEMETRY_SRT")] : []);
        var registered = new List<AiRegisteredArtifact>();
        foreach (var (artifact, kind) in inventory)
        {
            CheckCapacity(checked(artifact.Bytes + 2L * 1024 * 1024 * 1024));
            await using var staged = Temporary();
            Stream content = staged;
            if (kind == "TELEMETRY_SRT")
                content = telemetry;
            else
                await _client.DownloadArtifactAsync(admission, result, artifact.ArtifactId, content, ct);
            content.Position = 0;
            var key = $"anh02/real/{admission.AttemptId:D}/{artifact.ArtifactId:D}";
            var durable = await _artifacts.WriteAsync(key, content, artifact.Bytes, artifact.MediaType, ct);
            if (durable.Key != key || durable.SizeBytes != artifact.Bytes || durable.Sha256 != artifact.Sha256 || durable.MediaType != artifact.MediaType)
                throw new InvalidDataException("ARTIFACT_DURABLE_MISMATCH");
            registered.Add(new(artifact.ArtifactId, artifact.Sha256, artifact.Bytes, artifact.MediaType, kind, key, artifact.Width, artifact.Height));
        }
        var source = await _repository.ReadSourceAsync(work, ct);
        var resolve = source.Drone is { } pin
            ? DroneClipTrack.ResolveFrames(pin, AiVideoTelemetry.ParseSrt(Encoding.UTF8.GetString(telemetry.ToArray()),
                proof.EndMs, 0, trimFinalCueToVideo: true))
            : null;
        var proposals = result.Detections.Select(d =>
        {
            if (!_settings.ClassMap.TryGetValue(d.SourceClass, out var code)) throw new InvalidDataException("UNKNOWN_SOURCE_CLASS");
            var bbox = AiWorkerCoordinates.DecimalNormalizedBox(d.Bbox);
            var payload = JsonSerializer.SerializeToNode(new
            {
                contractVersion = admission.ContractVersion,
                resultId = result.ResultId,
                sourceVideoFileId = admission.SourceVideoFileId,
                sourceVideoSha256 = admission.InputSha256,
                frameArtifactId = d.FrameArtifactId,
                sourceClass = d.SourceClass,
                timestampMs = d.TimestampMs,
                bbox,
                confidence = d.Confidence,
                telemetry = result.Telemetry,
                roadMaskStatus = result.RoadMaskStatus,
                limitations = result.Limitations,
                groundLocationStatus = "NOT_MEASURED",
                proposalOnly = true
            }, AiWorkerWireContract.JsonOptions);
            if (resolve is not null)
            {
                var cell = resolve(d.TimestampMs);
                payload!["droneSectionVersionId"] = cell?.SectionVersionId;
                payload["droneSegmentId"] = cell?.SegmentId;
                if (cell is null) payload["droneFrameStatus"] = "OUTSIDE_VERIFIED_SCOPE";
            }
            return new AiProposedDetection(d.DetectionId, d.FrameArtifactId, d.SourceClass, code, (decimal)d.Confidence, payload!.ToJsonString());
        }).ToArray();
        await _repository.CompleteAsync(work.Id, owner, admission.AttemptId, registered, proposals, _settings.ClassMap, _clock.GetUtcNow(), ct);
    }

    private async Task<bool> ValidateResultTelemetryAsync(AiWorkerAdmission admission, AiWorkerResult result,
        AiVideoGpsProof proof, MemoryStream contents, CancellationToken ct)
    {
        if (result.Telemetry is not { Outcome: "EXTRACTED_VALID", SrtArtifact: { } artifact } ||
            artifact.Sha256 != proof.SrtSha256 || artifact.Bytes != proof.SrtBytes)
            return false;
        try
        {
            await _client.DownloadArtifactAsync(admission, result, artifact.ArtifactId, contents, ct);
            var srt = new UTF8Encoding(false, true).GetString(contents.ToArray());
            var intervals = AiVideoTelemetry.ParseSrt(srt, proof.EndMs, 0, trimFinalCueToVideo: true);
            // Full continuous coverage was proved by preflight. Verify the returned bytes
            // and each detection timestamp against its exact half-open video interval.
            return AiVideoTelemetry.Covers(intervals, proof.StartMs, proof.EndMs) &&
                result.Detections.All(d => d.TimestampMs >= proof.StartMs && d.TimestampMs < proof.EndMs);
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return false;
        }
    }
    private Task FailAsync(AiVideoWorkItem work, string owner, string code, bool retryable, CancellationToken ct)
        => ChangeAsync(work, owner, retryable ? AiVideoWorkState.RetryableFailed : AiVideoWorkState.TerminalFailed, code, TimeSpan.Zero, ct);
    private Task RescheduleAsync(AiVideoWorkItem work, string owner, CancellationToken ct) => ChangeAsync(work, owner, null, null, _settings.RetryDelay, ct);
    private Task ChangeAsync(AiVideoWorkItem work, string owner, AiVideoWorkState? target, string? code, TimeSpan delay, CancellationToken ct)
    {
        var now = _clock.GetUtcNow(); return _repository.ChangeAsync(work.Id, owner, work.CurrentAttemptId, target, code, now, now.Add(delay), ct);
    }
    private async Task<AiWorkerStatus?> DeliverTelemetryAsync(AiVideoWorkItem work, AiWorkerAdmission admission,
        AiVideoSource source, string owner, CancellationToken ct)
    {
        var expected = admission.TelemetryInput!;
        AiVideoSrt? saved;
        if (expected.Source == "PAIRED_SRT")
        {
            var pair = await ReadPairAsync(source, ct);
            if (pair is null) saved = null;
            else (_, saved) = await StageAndProbeAsync(source, ct, pair);
        }
        else
        {
            saved = _srtExtractor is null ? null :
                await _srtExtractor.ReadAsync(admission.SourceVideoFileId, admission.InputSha256, ct);
            if (saved?.Content is null && _srtExtractor is not null)
                (_, saved) = await StageAndProbeAsync(source, ct);
        }
        if (saved is not { Content: { } bytes } || saved.Sha256 != expected.Sha256 || saved.Bytes != expected.Bytes ||
            saved.StreamIndex != expected.StreamIndex || saved.ExtractorVersion != expected.ExtractorVersion)
        {
            await FailAsync(work, owner, "TELEMETRY_INPUT_MISMATCH", true, ct);
            return null;
        }
        using var input = new MemoryStream(bytes, writable: false);
        return await _client.UploadTelemetryInputAsync(admission, input, ct);
    }
    private async Task<AiPairedTelemetryFile?> ReadPairAsync(AiVideoSource source, CancellationToken ct)
    {
        try { return await _repository.ReadPairedGpsSourceAsync(source, ct); }
        catch (AiRequestException e) when (e.Code == "paired_telemetry_provenance_invalid")
        {
            throw new InvalidDataException("PAIRED_TELEMETRY_PROVENANCE_INVALID", e);
        }
    }

    private async Task<AiVideoSrt> ReadPairedSidecarAsync(AiPairedTelemetryFile pair, AiWorkerVideoMetadata metadata,
        CancellationToken ct)
    {
        if (metadata is not { StartMs: int start, EndMs: int end })
            return new("VIDEO_TIMELINE_UNAVAILABLE", null, PairedExtractorVersion);
        if (pair.File.Bytes is <= 0 or > AiVideoTelemetry.MaximumSrtBytes)
            return new("INVALID_TELEMETRY", null, PairedExtractorVersion);
        await using var input = await _uploads.OpenReadAsync(pair.File.ObjectKey, ct);
        using var original = new MemoryStream((int)pair.File.Bytes);
        await CopySourceAsync(input, original, pair.File.Bytes, pair.File.Sha256, ct);
        try
        {
            var text = new UTF8Encoding(false, true).GetString(original.ToArray());
            var intervals = AiVideoTelemetry.ParseSrt(text, end, pair.OffsetMs);
            if (!AiVideoTelemetry.Covers(intervals, start, end))
                return new("GPS_COVERAGE_GAP", null, PairedExtractorVersion);
            var content = AiVideoTelemetry.RenderSrt(intervals);
            if (content.Length > AiVideoTelemetry.MaximumSrtBytes)
                return new("INVALID_TELEMETRY", null, PairedExtractorVersion);
            var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
            return new("EXTRACTED_VALID", null, PairedExtractorVersion, hash, content.LongLength, content, end, start);
        }
        catch (Exception e) when (e is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return new("INVALID_TELEMETRY", null, PairedExtractorVersion);
        }
    }

    private async Task<(AiWorkerVideoMetadata Metadata, AiVideoSrt? Srt)> StageAndProbeAsync(AiVideoSource source,
        CancellationToken ct, AiPairedTelemetryFile? pair = null)
    {
        // Native ffprobe cannot open a Windows delete-pending file. Close our
        // owned handle before invoking it, then remove only this random file.
        var staged = Temporary(deleteOnClose: false);
        var path = staged.Name;
        try
        {
            await using (staged)
            await using (var input = await _uploads.OpenReadAsync(source.ObjectKey, ct))
                await CopySourceAsync(input, staged, source.Bytes, source.Sha256, ct);
            AiWorkerVideoMetadata metadata;
            try { metadata = await _probe.ProbeAsync(path, ct); }
            catch (InvalidDataException e) { throw new InvalidDataException("VIDEO_METADATA_INVALID", e); }
            if (pair is not null) return (metadata, await ReadPairedSidecarAsync(pair, metadata, ct));
            var srt = _srtExtractor is null ? null :
                await _srtExtractor.ExtractAsync(source.FileId, source.Sha256, path, metadata.DurationMs, ct);
            if (_logger is not null && srt is { Outcome: not "EXTRACTED_VALID" })
                TelemetryWarning(_logger, source.FileId, srt.Outcome, null);
            return (metadata, srt);
        }
        finally { await staged.DisposeAsync(); File.Delete(path); }
    }
    private FileStream Temporary(bool deleteOnClose = true)
    {
        EnsureSafeRoot();
        return new FileStream(Path.Combine(_settings.TempRoot, "be-ai-" + Guid.NewGuid().ToString("N") + ".tmp"), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.Read, 64 * 1024, FileOptions.Asynchronous | (deleteOnClose ? FileOptions.DeleteOnClose : FileOptions.None));
    }
    private void EnsureSafeRoot()
    {
        for (var directory = new DirectoryInfo(_settings.TempRoot); directory is not null; directory = directory.Parent)
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("UNSAFE_TEMP_STORAGE");
        Directory.CreateDirectory(_settings.TempRoot);
    }
    private void CheckCapacity(long reservation)
    {
        EnsureSafeRoot();
        long used = 0;
        foreach (var entry in new DirectoryInfo(_settings.TempRoot).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("UNSAFE_TEMP_STORAGE");
            if (entry is FileInfo file) used = checked(used + file.Length);
        }
        var free = _availableSpoolBytes(_settings.TempRoot);
        if (reservation < 0 || reservation > _settings.DiskBudgetBytes - used || free < _settings.MinimumFreeBytes || reservation > free - _settings.MinimumFreeBytes)
            throw new IOException("DISK_BUDGET_EXCEEDED");
    }

    private static long AvailableSpoolBytes(string path) =>
        new DriveInfo(AiVideoSpoolVolume.ResolvePath(path, DriveInfo.GetDrives().Select(drive => drive.Name))).AvailableFreeSpace;

    internal static async Task CopySourceAsync(Stream source, Stream destination, long bytes, string sha256, CancellationToken ct)
    {
        if (bytes <= 0 || sha256 is null || !System.Text.RegularExpressions.Regex.IsMatch(sha256, "\\A[0-9a-f]{64}\\z")) throw new InvalidDataException("SOURCE_CHECKSUM_MISMATCH");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[64 * 1024]; long copied = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, copied == bytes ? 1 : (int)Math.Min(buffer.Length, bytes - copied)), ct);
            if (read == 0) break;
            if (read > bytes - copied) throw new InvalidDataException("SOURCE_CHECKSUM_MISMATCH");
            copied += read; hash.AppendData(buffer, 0, read); await destination.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (copied != bytes || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SOURCE_CHECKSUM_MISMATCH");
    }
}
