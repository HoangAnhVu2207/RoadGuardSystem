using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Defects;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Services.Defects;
using RoadGuardSystem.Services.Integration;

namespace RoadGuardSystem.Services.Implementations.Defects;

public sealed partial class CandidateDecisionService
{
    public Task<SourceReadResult<AiCandidateOperationsPageDto>> SearchAiAsync(Guid actor, UserRoleCode role,
        Guid project, AiCandidateOperationsQuery input, IRoutingCursorCodec codec, CancellationToken ct)
        => ScopedReadAsync<AiCandidateOperationsPageDto>(actor, role, project, async token =>
        {
            var search = Normalize(input.Search)?.ToLowerInvariant();
            var sourceStatus = Normalize(input.SourceStatus)?.ToUpperInvariant();
            var decision = Normalize(input.Decision)?.ToUpperInvariant();
            if (input.MissionId == Guid.Empty || search?.Length > 80 || input.Limit is < 1 or > 100 ||
                sourceStatus is not (null or "READY" or "SOURCE_NOT_READY" or "HISTORICAL") ||
                decision is not (null or "UNDECIDED" or "CONFIRM" or "LINK" or "DISMISS"))
                throw new CaseWorkflowException(400, "bad_request");

            const string purpose = "operations.ai-candidates.v1";
            var binding = new { project, input.MissionId, search, sourceStatus, decision };
            if (!RoutingOperationsCursor.TryDecode(codec, input.Cursor, actor, purpose, binding, out var offset))
                throw new CaseWorkflowException(400, "invalid_cursor");

            var items = new List<AiCandidateOperationsItemDto>();
            var after = offset?.Id;
            const int batch = 51;
            while (true)
            {
                var frames = await repository.SearchMissionFramesAsync(project, input.MissionId, search, after, batch, token);
                foreach (var frame in frames)
                {
                    after = frame.CandidateId;
                    var head = await repository.CurrentBySourceAsync(project, CandidateSourceKind.AiDetection, frame.CandidateId, token);
                    var current = head?.Decision switch
                    {
                        "KEEP_NEW" => "CONFIRM",
                        "LINK_EXISTING" => "LINK",
                        "REJECT" => "DISMISS",
                        _ => "UNDECIDED"
                    };
                    if (decision is not null && decision != current) continue;
                    var proof = await ResolveFrameAsync(actor, role, project, frame, token);
                    var trace = proof is null ? null : await ReadAiTraceAsync(frame, proof, token);
                    var status = trace?.SourceStatus ?? "SOURCE_NOT_READY";
                    if (sourceStatus is not null && sourceStatus != status) continue;
                    if (items.Count == input.Limit)
                        return new(items, RoutingOperationsCursor.Encode(codec, actor, purpose, binding, new(items[^1].CandidateId)));

                    var canDecide = status == "READY" && current == "UNDECIDED" && proof?.Disposition is null;
                    items.Add(new(frame.CandidateId, frame.MissionId, frame.SourceId, proof?.TypeCode,
                        status, current, canDecide, canDecide ? FrameVersion(frame, proof!) : null,
                        proof is null ? null : new(frame.Latitude, frame.Longitude, frame.AccuracyMeters), trace));
                }
                if (frames.Length < batch) return new(items, null);
            }
        }, ct);

    private async Task<AiCandidateTraceDto> ReadAiTraceAsync(AiMissionFrame frame, AiCandidateFactsV1 proof, CancellationToken ct)
    {
        var box = proof.BoundingBox;
        var validBox = box is { X: >= 0 and <= 1, Y: >= 0 and <= 1, Width: > 0 and <= 1, Height: > 0 and <= 1 } &&
            box.X + box.Width <= 1 && box.Y + box.Height <= 1;
        var clip = proof.SourceVideoFileId == Guid.Empty || string.IsNullOrWhiteSpace(proof.SourceVideoFileVersion)
            ? null
            : await repository.ReadMissionClipAsync(frame.ProjectId, frame.MissionId, proof.SourceVideoFileId, frame.RouteVersionId, ct);
        var hasTrace = clip is { ClipId: var clipId, LegId: var legId, Generation: > 0 }
            && clipId != Guid.Empty && legId != Guid.Empty && !string.IsNullOrWhiteSpace(clip.MissionGeometryVersion)
            && validBox && proof.TimestampMs >= 0;

        return new(hasTrace ? clip!.IsCurrent ? "READY" : "HISTORICAL" : "SOURCE_NOT_READY",
            frame.FrameFileId, frame.FrameFileVersion, frame.RouteVersionId, proof.GeometryVersion, "EPSG:4326",
            proof.TimestampMs >= 0 ? proof.TimestampMs : null, validBox ? new(box!.X, box.Y, box.Width, box.Height) : null,
            proof.FrameWidth, proof.FrameHeight, proof.SourceVideoFileId == Guid.Empty ? null : proof.SourceVideoFileId,
            proof.SourceVideoFileVersion, clip?.ClipId, clip?.LegId, clip?.Generation, clip?.MissionGeometryVersion);
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}