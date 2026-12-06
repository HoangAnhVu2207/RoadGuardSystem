using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Processing;
using RoadGuardSystem.Services.Defects;
using RoadGuardSystem.Services.Integration;
using RoadGuardSystem.Services.Processing.Worker;

namespace RoadGuardSystem.Services.Implementations.Defects;

public sealed partial class CandidateDecisionService
{
    public Task<SourceReadResult<SourceDecisionView>> CurrentBySourceAsync(Guid actor, UserRoleCode role, Guid project,
        string? kind, Guid source, CancellationToken ct)
    {
        var type = kind switch { "REPORT" => CandidateSourceKind.Report, "AI_DETECTION" => CandidateSourceKind.AiDetection, _ => CandidateSourceKind.Unknown };
        if (source == Guid.Empty || type == CandidateSourceKind.Unknown)
            return Task.FromResult(new SourceReadResult<SourceDecisionView>(400, "validation_error"));
        return ScopedReadAsync(actor, role, project, token => repository.CurrentBySourceAsync(project, type, source, token), ct);
    }

    public async Task<SourceReadResult<DefectSourcePage>> SourcesAsync(Guid actor, UserRoleCode role, Guid project,
        Guid defect, int limit, string? cursor, CancellationToken ct)
    {
        int afterKind = 0;
        Guid afterId = Guid.Empty;
        if (limit is < 1 or > 100 || defect == Guid.Empty) return new(400, "validation_error");
        if (cursor is not null && (cursor.Length != 100 || cursor.Split('.') is not [var p, var d, var k, var s] ||
            p != project.ToString("N") || d != defect.ToString("N") || k is not ("1" or "2" or "3") ||
            !int.TryParse(k, out afterKind) || !Guid.TryParseExact(s, "N", out afterId)))
            return new(400, "invalid_cursor");

        var result = await ScopedReadAsync(actor, role, project, token => repository.SourcesAsync(project, defect, limit, afterKind, afterId, token), ct);
        if (result.Value is not { } page) return result;
        var workTelemetry = new Dictionary<Guid, AiTelemetryView>();
        for (var i = 0; i < page.Items.Length; i++)
        {
            if (page.Items[i].DetectionId is not Guid id) continue;
            var item = page.Items[i];
            AiCandidateFactsV1? facts;
            if (item.Mode == "REAL")
            {
                if (realAi is null) return new(503, "dependency_unavailable");
                var captured = await realAi.ReadAsync(project, id, ct);
                try { facts = captured is null ? null : RealAiCandidateFactsReader.Validate(captured, project, id); }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
                { facts = null; }
            }
            else
            {
                var reader = aiReaders.SingleOrDefault();
                if (reader is null) return new(503, "dependency_unavailable");
                var resolved = await reader.ResolveAsync(actor, role, project, id, cancellationToken: ct);
                if (resolved.Status == AnhHuyProducerStatus.Forbidden) return new(403, "access_forbidden");
                facts = resolved.Facts;
            }
            if (facts is null)
            {
                page.Items[i] = item with { EvidenceStatus = "SOURCE_NOT_READY" };
                continue;
            }
            SourceGps? gps = null;
            if (facts.Mode == "REAL")
            {
                if (telemetry is null) return new(503, "dependency_unavailable");
                if (!workTelemetry.TryGetValue(facts.RunId, out var track))
                {
                    try { track = await telemetry.GetAsync(actor, role, project, facts.RunId, ct); }
                    catch (AiRequestException ex) { return new(ex.Status, ex.Code); }
                    workTelemetry.Add(facts.RunId, track);
                }
                if (track.AttemptId == facts.AttemptId && AiVideoTelemetry.At(track.Intervals, facts.TimestampMs) is { } interval)
                    gps = new SourceGps("DRONE_REFERENCE_" + track.Status, (double)interval.Latitude, (double)interval.Longitude);
            }
            var b = facts.BoundingBox;
            var frame = new SourceEvidence("AI_FRAME", facts.FrameFileId, null, $"/api/v1/files/{facts.FrameFileId}/content",
                Gps: gps, TimestampMs: facts.TimestampMs, BoundingBox: [b.X, b.Y, b.Width, b.Height], FrameWidth: facts.FrameWidth, FrameHeight: facts.FrameHeight);
            page.Items[i] = item with { EvidenceStatus = "AVAILABLE", Evidence = [frame] };
        }
        return result;
    }

    private async Task<SourceReadResult<T>> ScopedReadAsync<T>(Guid actor, UserRoleCode role, Guid project,
        Func<CancellationToken, Task<T?>> read, CancellationToken ct) where T : class
    {
        if (role != UserRoleCode.ProjectManager) return new(403, "access_forbidden");
        try
        {
            var value = await repository.ReadConsistentlyAsync(async token =>
            {
                await cases.GuardAsync(actor, role, [], project, async (p, inner) => await scope.AuthorizeAsync(actor, role, p, inner) is not null, token);
                return await read(token);
            }, ct);
            return value is null ? new(404, "not_found") : new(200, Value: value);
        }
        catch (CaseWorkflowException ex) { return new(ex.Status, ex.Code); }
    }
}
