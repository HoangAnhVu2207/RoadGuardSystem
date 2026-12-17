using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Defects;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Services.Defects;
using RoadGuardSystem.Services.Integration;
using RoadGuardSystem.Services.Reports;

namespace RoadGuardSystem.Services.Implementations.Defects;

public sealed partial class CandidateDecisionService
{
    public async Task<SourceReadResult<AiCandidatePageDto>> PendingAiAsync(Guid actor, UserRoleCode role,
        Guid project, Guid mission, string? cursor, int limit, CancellationToken ct)
    {
        if (project == Guid.Empty || mission == Guid.Empty || limit is < 1 or > 100) return new(400, "bad_request");
        Guid? after = null;
        if (cursor is not null)
        {
            if (cursor.Length != 98 || cursor.Split('.') is not [var p, var m, var c] || p != project.ToString("N") ||
                m != mission.ToString("N") || !Guid.TryParseExact(c, "N", out var id) || id == Guid.Empty)
                return new(400, "bad_request");
            after = id;
        }

        return await ScopedReadAsync<AiCandidatePageDto>(actor, role, project, async token =>
        {
            var items = new List<AiCandidateItemDto>();
            // Read ahead until the next eligible frame. An invalid proof must neither leak nor underfill a page.
            var batch = limit + 1;
            while (true)
            {
                var frames = await repository.PendingFramesAsync(project, mission, after, batch, token);
                foreach (var frame in frames)
                {
                    after = frame.CandidateId;
                    var proof = await ResolveFrameAsync(actor, role, project, frame, token);
                    if (proof is null || proof.Disposition is not null) continue;
                    if (items.Count == limit) return new(items, $"{project:N}.{mission:N}.{items[^1].CandidateId:N}");
                    items.Add(new(frame.CandidateId, proof.TypeCode, frame.FrameFileId,
                        MeasuredPoint(frame), FrameVersion(frame, proof), frame.SourceId)
                    {
                        Trace = await ReadAiTraceAsync(frame, proof, token)
                    });
                }
                if (frames.Length < batch) return new(items, null);
            }
        }, ct);
    }

    private async Task<AiCandidateFactsV1?> ResolveFrameAsync(Guid actor, UserRoleCode role, Guid project,
        AiMissionFrame frame, CancellationToken ct)
    {
        var reader = aiReaders.SingleOrDefault() ?? throw new CaseWorkflowException(503, "service_unavailable");
        var result = await reader.ResolveAsync(actor, role, project, frame.CandidateId, cancellationToken: ct);
        if (result.Status == AnhHuyProducerStatus.Forbidden) Throw(result.Status);
        if (result.Status != AnhHuyProducerStatus.Ready || result.Facts is not { } proof ||
            frame.ProjectId != project || proof.ProjectId != project || proof.DetectionId != frame.CandidateId ||
            frame.SourceId == Guid.Empty || frame.MissionId == Guid.Empty || frame.RouteVersionId == Guid.Empty ||
            frame.FrameFileId == Guid.Empty || frame.EvidenceId == Guid.Empty || frame.EvidenceId == frame.FrameFileId ||
            frame.EvidenceId == frame.SourceId || frame.EvidenceId == frame.CandidateId || string.IsNullOrWhiteSpace(frame.FrameFileVersion) ||
            proof.FrameFileId != frame.FrameFileId || proof.FrameFileVersion != frame.FrameFileVersion ||
            proof.RouteVersionId != frame.RouteVersionId || string.IsNullOrWhiteSpace(proof.SourceVersion) ||
            string.IsNullOrWhiteSpace(proof.GeometryVersion) || !FixedDefectCatalog.Contains(proof.TypeCode) ||
            frame.Latitude is < -90 or > 90 || frame.Longitude is < -180 or > 180 || frame.AccuracyMeters < 0)
            return null;
        return proof;
    }

    private static AiCandidatePointDto? MeasuredPoint(AiMissionFrame frame) =>
        frame is { Latitude: decimal lat, Longitude: decimal lon, AccuracyMeters: decimal accuracy }
            ? new(lat, lon, accuracy) : null;

    private static string FrameVersion(AiMissionFrame frame, AiCandidateFactsV1 proof)
        => Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { frame, proof.SourceVersion, proof.GeometryVersion, proof.TelemetryReview, proof.TypeCode })));

    public async Task<SourceReadResult<AiDecisionResponseDto>> DecideAiAsync(Guid actor, UserRoleCode role, Guid project,
        Guid candidate, AiDecisionRequestDto request, string version, Guid key, Guid? correlation, CancellationToken ct)
    {
        if (role != UserRoleCode.ProjectManager) return new(403, "access_forbidden");
        if (project == Guid.Empty || candidate == Guid.Empty || key == Guid.Empty) return new(400, "bad_request");
        var input = request.Classification;
        var severity = input?.Severity switch
        {
            "LOW" => DefectSeverity.Low,
            "MEDIUM" => DefectSeverity.Medium,
            "HIGH" => DefectSeverity.High,
            "CRITICAL" => DefectSeverity.Critical,
            _ => DefectSeverity.Unknown
        };
        var decision = request.Decision switch
        {
            "CONFIRM" when request.TargetDefectId is null && input?.DefectTypeCode is { } type &&
                type != "REPAIR_PATCH" && FixedDefectCatalog.Contains(type) && severity != DefectSeverity.Unknown
                => CandidateDecisionKind.KeepNew,
            "LINK" when input is null && request.TargetDefectId is { } target && target != Guid.Empty => CandidateDecisionKind.LinkExisting,
            "DISMISS" when input is null && request.TargetDefectId is null => CandidateDecisionKind.Reject,
            _ => CandidateDecisionKind.Unknown
        };
        var reason = request.Reason?.Trim();
        if (decision == CandidateDecisionKind.Unknown || string.IsNullOrEmpty(reason) || reason.Length > 1000)
            return new(422, "validation_error");

        async Task<(AiMissionFrame Frame, AiCandidateFactsV1 Proof)> Guard(CancellationToken token)
        {
            await cases.GuardAsync(actor, role, [], project, async (p, inner) =>
                await scope.AuthorizeAsync(actor, role, p, inner) is not null, token);
            var frame = await repository.LockMissionFrameAsync(project, candidate, token);
            await repository.LockAiSourceAsync(candidate, token);
            var proof = await ResolveFrameAsync(actor, role, project, frame, token)
                ?? throw new CaseWorkflowException(409, "source_not_ready");
            // A B6 frame without ground measurements must still be pinned to a current, verifiable clip.
            if (MeasuredPoint(frame) is null && (await ReadAiTraceAsync(frame, proof, token)).SourceStatus != "READY")
                throw new CaseWorkflowException(409, "source_not_ready");
            return (frame, proof);
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { project, candidate, version, request = request with { Reason = reason } }))).ToLowerInvariant();
        try
        {
            var execution = await Huy01CommandExecution.ExecuteAsync(handler => idempotency.ExecuteSerializableAsync(
                actor, project, "b4.ai.decision.v1", key.ToString("D"), fingerprint, handler, ct,
                receiptAccessGuard: async token => { await Guard(token); }), async token =>
            {
                var (frame, proof) = await Guard(token);
                if (proof.Disposition is not null || version != FrameVersion(frame, proof) ||
                    await repository.CurrentBySourceAsync(project, CandidateSourceKind.AiDetection, candidate, token)
                        is not { Status: "UNDECIDED" })
                    throw new CaseWorkflowException(412, "concurrency_conflict");
                var facts = CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.AiDetection,
                    candidate, proof.SourceVersion), project, proof.GeometryVersion);
                CandidateDecisionResponseFact write;
                string? outputSeverity = null;
                if (decision == CandidateDecisionKind.Reject)
                    write = await repository.SaveRejectAsync(actor, facts, null, reason, correlation, token);
                else
                {
                    var target = request.TargetDefectId is { } id
                        ? await repository.LockAiTargetAsync(project, frame.RouteVersionId, id, token) : null;
                    var classification = input is null ? null : CandidateClassification.Create(frame.RouteVersionId,
                        input.DefectTypeCode!, null, severity, proof.SegmentId);
                    write = await repository.SaveAcceptedAsync(actor, facts, decision, classification, request.TargetDefectId,
                        target?.Version, null, reason, correlation, token);
                    if (decision == CandidateDecisionKind.KeepNew)
                        await repository.ConfirmAiDefectAsync(actor, write.DefectId!.Value, frame, reason, correlation, token);
                    outputSeverity = (target?.Severity ?? severity).ToString().ToUpperInvariant();
                }
                var response = new AiDecisionResponseDto(candidate, write.DefectId, frame.SourceId, write.Version, outputSeverity);
                return (write.Id, JsonSerializer.Serialize(response));
            }, ex => ex is CaseWorkflowException { Code: "concurrency_conflict" });
            return execution.Status == IdempotencyOperationStatus.Conflict ? new(409, "idempotency_conflict")
                : new(200, Value: JsonSerializer.Deserialize<AiDecisionResponseDto>(execution.OutcomeJson));
        }
        catch (CaseWorkflowException ex) { return new(ex.Status, ex.Code); }
    }
}
