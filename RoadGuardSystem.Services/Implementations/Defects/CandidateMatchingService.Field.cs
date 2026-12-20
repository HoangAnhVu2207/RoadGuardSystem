using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Services.Candidates;
using RoadGuardSystem.Services.Integration;

namespace RoadGuardSystem.Services.Implementations.Defects;

public sealed partial class CandidateMatchingService
{
    private async Task<CandidateMatchResult> MatchFieldAsync(Guid actor, UserRoleCode role, Guid project, Guid sourceId,
        bool expand, int pageSize, string? cursor, CancellationToken token)
    {
        if (fieldSources is null) return new(409, "source_not_ready");
        if (cursor is { Length: > 4096 }) return new(400, "validation_error");
        try
        {
            return await repository.ReadConsistentlyAsync(async ct =>
            {
                await cases.GuardAsync(actor, role, [], project, async (id, inner) =>
                    await scope.AuthorizeAsync(actor, role, id, inner) is not null, ct);
                var read = await fieldSources.ReadForMatchingInTransactionAsync(actor, project, sourceId, ct);
                if (read.Status != 200) return new CandidateMatchResult(read.Status, read.Code);
                var source = read.Facts!;
                var resolved = await producer.ResolveGeometryAsync(actor, role, project, source.RouteVersionId, source.SegmentSetId,
                    requireCurrent: true, cancellationToken: ct);
                if (resolved.Status == AnhHuyProducerStatus.Forbidden) return Failure(resolved.Status);
                // Incomplete historical metadata permits manual source review, never geometric write authority.
                var geometry = resolved.Status == AnhHuyProducerStatus.Ready ? resolved.Facts : null;
                var geometryVersion = geometry?.Version ?? source.GeometryVersion;
                var assigned = source.SegmentId is Guid id ? new[] { id } : [];
                var neighbors = (geometry?.Segments ?? []).Where(x => assigned.Contains(x.Id)).SelectMany(x => new[] { x.PreviousId, x.NextId })
                    .Where(x => x.HasValue).Select(x => x!.Value).ToArray();
                var targets = (await repository.MatchTargetsAsync(project, ct)).Where(x => x.RouteVersionId == source.RouteVersionId &&
                    x.DefectTypeCode == source.DefectTypeCode && x.State is not ("Rejected" or "Unknown")).ToArray();
                var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(targets.OrderBy(x => x.DefectId)))).ToLowerInvariant();
                var offset = 0;
                if (cursor is not null)
                {
                    Cursor? decoded;
                    try { decoded = JsonSerializer.Deserialize<Cursor>(Convert.FromBase64String(cursor)); }
                    catch (Exception error) when (error is FormatException or JsonException) { return new CandidateMatchResult(400, "validation_error"); }
                    if (decoded is null || decoded.ProjectId != project || decoded.SourceKind != "FIELD_OBSERVATION" ||
                        decoded.SourceId != sourceId || decoded.Expand != expand || decoded.Offset < 0) return new(400, "validation_error");
                    if (decoded.SourceVersion != source.Version || decoded.GeometryVersion != geometryVersion || decoded.TargetHash != hash)
                        return new(409, "candidate_stale");
                    offset = decoded.Offset;
                }
                var matches = CandidateMatcher.Match(project, assigned, neighbors, targets.Select(x =>
                    new CandidateMatchFact(x.DefectId, project, x.Version, x.SegmentId, null, x.DefectId == source.CurrentDefectId)).ToArray(),
                    expand, false, source.LocationStatus);
                if (offset > matches.Count) return new(400, "validation_error");
                var items = matches.Skip(offset).Take(pageSize).Select(x =>
                {
                    var target = targets.Single(t => t.DefectId == x.DefectId);
                    var reasons = x.ReasonCodes.Concat(new[] { "SAME_DEFECT_TYPE", "MANUAL_SOURCE_DECISION_REQUIRED" });
                    if (geometry is null) reasons = reasons.Append("GEOMETRY_METADATA_UNAVAILABLE_MANUAL_REVIEW");
                    if (target.State is "Resolved" or "Closed") reasons = reasons.Append("TARGET_REPAIRED_REVIEW_RECURRENCE");
                    return new CandidateMatchItemDto(x.DefectId, x.Version, x.SegmentId, x.PriorityGroup, null, null,
                        reasons.ToArray(), [], new(target.LinkedReportIds.Count + (target.LinkedFieldObservationIds?.Count ?? 0)), "NOT_MEASURED", null, "FIELD_POSITION_UNCONFIRMED");
                }).ToArray();
                var next = offset + items.Length < matches.Count ? Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new Cursor(
                    project, "FIELD_OBSERVATION", sourceId, source.Version, geometryVersion, expand, hash, offset + items.Length))) : null;
                return new(200, Page: new(new("FIELD_OBSERVATION", sourceId, source.Version), geometryVersion,
                    "field-source-review-1", items, next, source.LocationStatus, source.EvidenceFileIds));
            }, token);
        }
        catch (CaseWorkflowException error) { return new(error.Status, error.Code); }
    }
}
