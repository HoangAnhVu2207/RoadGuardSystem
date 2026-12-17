using System.Text;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Cases;
using RoadGuardSystem.DTOs.Reports;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Cases;
using RoadGuardSystem.Services.Authorization;

namespace RoadGuardSystem.Services.Implementations.Cases;

public sealed class CaseReportDetailsService(ICaseReportDetailsRepository repository, IProjectScopeGuard scope,
    IUploadRepository files, TimeProvider clock) : ICaseReportDetailsService
{
    public async Task<CaseReportDetailResult> ReadAsync(Guid actor, UserRoleCode role, Guid caseId, int limit,
        string? cursor, CancellationToken token, string? search = null, string? sort = null)
    {
        if (role is not (UserRoleCode.Supervisor or UserRoleCode.ProjectManager)) return new(403, "access_forbidden");
        if (limit is < 1 or > 100) return new(400, "validation_error");
        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim().ToUpperInvariant();
        if (search?.Length > 80) return new(400, "validation_error");
        DateTimeOffset? before = null;
        Guid? afterId = null;
        if (cursor is not null)
        {
            try
            {
                if (cursor.Length > 512) return new(400, "validation_error");
                var decoded = JsonSerializer.Deserialize<Cursor>(Convert.FromBase64String(cursor));
                if (decoded is null || decoded.CaseId != caseId || decoded.Actor != actor || decoded.Limit != limit || decoded.Search != search || decoded.Sort != sort ||
                    decoded.ReceivedAt == default || decoded.ReportId == Guid.Empty)
                    return new(400, "validation_error");
                before = decoded.ReceivedAt;
                afterId = decoded.ReportId;
            }
            catch (Exception exception) when (exception is FormatException or JsonException)
            {
                return new(400, "validation_error");
            }
        }
        try
        {
            var rows = await repository.ReadAsync(actor, role, caseId, before, afterId, limit + 1,
                async (project, ct) => await scope.AuthorizeAsync(actor, role, project, ct) is not null, token, search, sort);
            var items = rows.Items.Take(limit).Select(row => new CaseReportDetailDto(caseId, row.Id, row.ReporterUserId,
                row.ReporterDisplayName, row.ReporterPhoneNumber, row.ReporterPhoneNumberConfirmed,
                row.Description, row.ReceivedAt,
                row.OriginalEvidence.Select(e => Evidence(caseId, row.Id, e)).ToArray(),
                row.Supplements.Select(s => new CaseReportSupplementDto(s.Id, s.Description, s.ReceivedAt,
                    s.Evidence.Select(e => Evidence(caseId, row.Id, e)).ToArray())).ToArray(),
                new CaseReportProgressDto(row.Progress.PublicStatus, row.Progress.Completed, row.Progress.Total,
                    row.Progress.Total > 0 && row.Progress.Completed == row.Progress.Total), row.CaseCode, row.ReportCode)).ToArray();
            var last = items.LastOrDefault();
            var next = rows.HasMore && last is not null
                ? Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                    new Cursor(actor, caseId, limit, last.ReceivedAt, last.ReportId, search, sort)))) : null;
            return new(200, Page: new(items, next));
        }
        catch (CaseWorkflowException exception) { return new(exception.Status, exception.Code); }
    }

    public async Task<CasePreviewResult> PreviewAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId,
        Guid fileId, CasePreviewGrant? grant, CancellationToken token, bool metadataOnly = false)
    {
        if (role != UserRoleCode.Supervisor) return new(403, "access_forbidden");
        if (caseId == Guid.Empty || reportId == Guid.Empty || fileId == Guid.Empty) return new(400, "bad_request");
        try
        {
            var file = await repository.PreviewAsync(actor, role, caseId, reportId, fileId,
                async (project, ct) => await scope.AuthorizeAsync(actor, role, project, ct) is not null, token);
            if (grant is null) return new(200, MediaType: file.MediaType, Version: file.Version);
            if (grant.Version != file.Version || clock.GetUtcNow() >= grant.ExpiresAt) return new(404, "not_found");

            if (metadataOnly)
            {
                var info = await files.GetFileMetadataAsync(fileId, token);
                if (info is null || info.Version != file.Version.FileVersion || info.ObjectKey != file.ObjectKey)
                    return new(404, "not_found");
                return new(200, Metadata: new(fileId, info.Status, info.ChecksumSha256, file.MediaType, info.SizeBytes, info.Version));
            }

            // The scope check commits before the object store is contacted.
            var stream = await files.OpenFileAsync(file.ObjectKey, token);
            return new(200, MediaType: file.MediaType, Stream: stream);
        }
        catch (CaseWorkflowException exception) when (exception.Status == 412) { return new(404, "not_found"); }
        catch (CaseWorkflowException exception) { return new(exception.Status, exception.Code); }
        catch (FileStorageException) { return new(503, "service_unavailable"); }
    }

    public async Task<CaseReportDetailResult> DownloadAsync(Guid actor, UserRoleCode role, Guid caseId,
        Guid reportId, Guid evidenceId, CancellationToken token)
    {
        if (role is not (UserRoleCode.Supervisor or UserRoleCode.ProjectManager)) return new(403, "access_forbidden");
        try
        {
            return new(200, Content: await repository.DownloadAsync(actor, role, caseId, reportId, evidenceId,
            async (project, ct) => await scope.AuthorizeAsync(actor, role, project, ct) is not null, token));
        }
        catch (CaseWorkflowException exception) { return new(exception.Status, exception.Code); }
        catch (FileStorageException) { return new(503, "dependency_unavailable"); }
    }

    private static CaseReportEvidenceDto Evidence(Guid caseId, Guid reportId, CaseEvidenceRow e) =>
        new(e.Id, e.FileId, e.FileVersion, e.SupplementId, e.CapturedAt, e.LocationSource,
            e.Latitude is decimal latitude ? new ReportEvidenceLocationDto(latitude, e.Longitude, e.AccuracyMeters) : null,
            $"/api/v1/cases/{caseId:D}/reports/{reportId:D}/evidence/{e.Id:D}/content");

    private sealed record Cursor(Guid Actor, Guid CaseId, int Limit, DateTimeOffset ReceivedAt, Guid ReportId, string? Search = null, string? Sort = null);
}
