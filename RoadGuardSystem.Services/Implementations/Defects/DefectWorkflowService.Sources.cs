using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Defects;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Defects;
using RoadGuardSystem.Services.Integration;
using RoadGuardSystem.Services.Reports;

namespace RoadGuardSystem.Services.Implementations.Defects;

public sealed partial class DefectWorkflowService
{
    public async Task<RouteRead<RouteDefectPageDto>> WorklistAsync(Guid actor, UserRoleCode role, Guid project, Guid route,
        int limit, string? cursor, CancellationToken token)
    {
        if (limit is < 1 or > 100 || route == Guid.Empty) return new(400, "bad_request");
        try
        {
            var page = await repository.InventoryAsync(project, route, ct => GuardProjectAsync(actor, role, project, ct), token);
            string Cursor(Guid last) => Fingerprint(new { actor, project, route, page.Version, limit, last });
            var offset = 0;
            if (cursor is not null)
            {
                offset = Array.FindIndex(page.Rows, row => Cursor(row.Id) == cursor) + 1;
                if (offset == 0) return new(400, "bad_request");
            }
            var items = page.Rows.Skip(offset).Take(limit).Select(row => new RouteDefectDto(
                row.Id, row.Code, Point(row.Point), row.Evidence.Select(p => p.FileId).Distinct().ToArray(),
                row.SourceIds, row.Status.ToString().ToUpperInvariant(), row.Version, row.Severity.ToString().ToUpperInvariant(),
                row.Evidence.Select(p => new ProjectEvidenceReferenceDto(p.SourceId, p.FileId)).ToArray(),
                row.AcceptedPackageId, row.PreviousDefectId, row.PriorPackageId, row.PriorAttemptId,
                row.MeasurementBlockReason is null, row.MeasurementBlockReason)).ToArray();
            var next = page.Rows.Length > offset + items.Length ? Cursor(items[^1].DefectId) : null;
            return new(200, Value: new(items, page.Version, next));
        }
        catch (CaseWorkflowException ex) { return new(ex.Status, ex.Code); }
    }

    public async Task<RouteRead<RouteDensityDto>> DensityAsync(Guid actor, UserRoleCode role, Guid project, Guid route,
        DateOnly from, DateOnly until, CancellationToken token)
    {
        if (route == Guid.Empty || from == default || until <= from) return new(400, "bad_request");
        try
        {
            var inventory = await repository.InventoryAsync(project, route, ct => GuardProjectAsync(actor, role, project, ct), token);
            var vietnam = TimeSpan.FromHours(7);
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), vietnam);
            var end = new DateTimeOffset(until.ToDateTime(TimeOnly.MinValue), vietnam);
            var points = inventory.Rows.Where(row => row.ConfirmedAt >= start && row.ConfirmedAt < end)
                .Select(row => new DensityPointDto(row.Id, Point(row.Point), 1, row.Severity.ToString().ToUpperInvariant())).ToArray();
            return new(200, Value: new(points.Length, points, inventory.GeometryVersion));
        }
        catch (CaseWorkflowException ex) { return new(ex.Status, ex.Code); }
    }

    private static RoutePointDto? Point(RouteDefectLocation? point) => point is null ? null :
        new(point.Latitude, point.Longitude, point.AccuracyMeters);

    public async Task<RouteRead<PointDecisionResultDto>> DecideSourcesAsync(Guid actor, UserRoleCode role, Guid project,
        Guid route, PointSourceDecisionDto request, string key, string etag, Guid? correlation, CancellationToken token)
    {
        if (role != UserRoleCode.ProjectManager) return new(403, "access_forbidden");
        if (!Guid.TryParseExact(key, "D", out var receipt) || receipt == Guid.Empty ||
            etag.Length != 66 || etag[0] != '"' || etag[^1] != '"' || !etag[1..^1].All(Uri.IsHexDigit))
            return new(400, "bad_request");
        var type = request.Classification?.DefectTypeCode;
        var severity = request.Classification?.Severity switch
        {
            "LOW" => DefectSeverity.Low,
            "MEDIUM" => DefectSeverity.Medium,
            "HIGH" => DefectSeverity.High,
            "CRITICAL" => DefectSeverity.Critical,
            _ => DefectSeverity.Unknown
        };
        if (project == Guid.Empty || route == Guid.Empty || !ValidReason(request.Reason) ||
            request.SourceIds is not { Length: > 0 } || !ValidEvidence(request.SourceIds) ||
            request.EvidenceFileIds is not { Length: > 0 } || !ValidEvidence(request.EvidenceFileIds) ||
            request.Action is not ("CREATE" or "LINK" or "SPLIT") ||
            (request.Action == "LINK"
                ? request.TargetDefectId is null || request.TargetDefectId == Guid.Empty || request.Classification is not null
                : request.TargetDefectId is not null || type is null or "REPAIR_PATCH" || !FixedDefectCatalog.Contains(type) ||
                    severity == DefectSeverity.Unknown))
            return new(422, "validation_error");

        var command = new PointSourceCommand(actor, project, route, etag[1..^1], request.Action,
            request.SourceIds.Order().ToArray(), request.TargetDefectId, request.Reason!.Trim(),
            request.EvidenceFileIds.Order().ToArray(), type, severity, correlation);
        var fingerprint = Fingerprint(command with { Correlation = null });
        Task Guard(CancellationToken ct) => GuardProjectAsync(actor, role, project, ct);
        try
        {
            var result = await Huy01CommandExecution.ExecuteAsync(handler => idempotency.ExecuteSerializableAsync(actor,
                project, "b4.point-source.v1", receipt.ToString("D"), fingerprint, handler, token, receiptAccessGuard: Guard),
                async ct =>
                {
                    await Guard(ct);
                    var written = await repository.DecideSourcesAsync(command, ct);
                    return (Guid.NewGuid(), JsonSerializer.Serialize(written));
                }, error => error is CaseWorkflowException { Code: "concurrency_conflict" });
            if (result.Status == IdempotencyOperationStatus.Conflict) return new(409, "idempotency_conflict");
            var body = JsonSerializer.Deserialize<PointDecisionReceipt>(result.OutcomeJson)!;
            return new(200, Value: new(body.DefectId, body.AffectedReportIds, body.Version));
        }
        catch (CaseWorkflowException ex) { return new(ex.Status, ex.Code); }
    }

    public async Task<ProjectEvidenceRead> EvidenceAsync(Guid actor, UserRoleCode role, Guid project, Guid source, Guid file,
        ProjectPreviewGrant? grant, CancellationToken token, bool metadataOnly = false)
    {
        if (source == Guid.Empty || file == Guid.Empty) return new(400, "bad_request");
        async Task<bool> CheckAi(Guid candidateId, Guid section, string version, CancellationToken ct)
        {
            if (ai is null) return false;
            var result = await ai.ResolveAsync(actor, role, project, candidateId, cancellationToken: ct);
            return result.Status == AnhHuyProducerStatus.Ready && result.Facts is { } proof &&
                proof.DetectionId == candidateId && proof.ProjectId == project && proof.RouteVersionId == section &&
                proof.FrameFileId == file && proof.FrameFileVersion == version;
        }

        try
        {
            var current = await repository.ProjectEvidenceAsync(role, project, source, file,
                ct => GuardProjectAsync(actor, role, project, ct), CheckAi, token);
            if (grant is null) return new(200, Version: current.Version, MediaType: current.MediaType);
            if (grant.Version != current.Version || grant.ExpiresAt <= (clock ?? TimeProvider.System).GetUtcNow())
                return new(404, "not_found");
            if (metadataOnly)
                return new(200, Metadata: new(file, "VERIFIED", current.Checksum, current.MediaType, current.SizeBytes, current.Version));
            if (files is null) return new(503, "service_unavailable");
            var stream = await files.OpenFileAsync(current.ObjectKey, token);
            return new(200, MediaType: current.MediaType, Stream: stream);
        }
        catch (CaseWorkflowException ex) { return new(ex.Status, ex.Code); }
        catch (FileStorageException) { return new(503, "service_unavailable"); }
    }
}
