using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Reports;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Reports;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Candidates;
using RoadGuardSystem.Services.Options;

namespace RoadGuardSystem.Services.Implementations.Defects;

public sealed class ReportPossibleMatchesService(IReportPossibleMatchesRepository repository, IProjectScopeGuard scope,
    IAnhHuyFactsRepository actors, IRoutingCursorCodec cursors, IOptions<ReportPossibleMatchesOptions> options)
    : IReportPossibleMatchesService
{
    private const string AlgorithmVersion = "report-match-v1";

    public Task<ReportPossibleMatchesResult> ReadAsync(Guid actor, UserRoleCode role, Guid projectId, Guid reportId,
        Guid evidenceId, int limit, string? cursor, CancellationToken token)
    {
        if (role != UserRoleCode.ProjectManager)
            return Task.FromResult(new ReportPossibleMatchesResult(403, "access_forbidden"));
        if (actor == Guid.Empty || projectId == Guid.Empty || reportId == Guid.Empty || evidenceId == Guid.Empty || limit is < 1 or > 50)
            return Task.FromResult(new ReportPossibleMatchesResult(400, "validation_error"));

        return repository.ReadConsistentlyAsync(async ct =>
        {
            if (!await actors.IsCurrentActorAsync(actor, role, ct) ||
                await scope.AuthorizeAsync(actor, role, projectId, ct) is null)
                return new ReportPossibleMatchesResult(403, "access_forbidden");

            var source = await repository.GetSourceAsync(projectId, reportId, evidenceId, ct);
            if (source is null) return new(404, "not_found");

            var radius = options.Value.RadiusMeters;
            var context = new SearchContext(AlgorithmVersion, actor, projectId, reportId, evidenceId, source.CaseId,
                Convert.ToBase64String(source.ReportVersion), Convert.ToBase64String(source.CaseVersion), radius, limit);
            Cursor? decoded = null;
            if (cursor is not null)
            {
                try
                {
                    decoded = JsonSerializer.Deserialize<Cursor>(cursors.Unprotect(cursor));
                }
                catch (Exception error) when (error is CryptographicException or FormatException or JsonException)
                {
                    return new(400, "validation_error");
                }
                if (decoded?.Context is null || decoded.After is null) return new(400, "validation_error");
                if (decoded.Context != context) return new(409, "candidate_stale");
            }

            var gpsAvailable = source.Latitude is >= -90 and <= 90 && source.Longitude is >= -180 and <= 180;
            var accuracy = gpsAvailable && source.AccuracyMeters >= 0 ? source.AccuracyMeters : null;
            var reasonCodes = !gpsAvailable ? new[] { "GPS_MISSING" } :
                accuracy is null ? ["ACCURACY_UNAVAILABLE"] : Array.Empty<string>();
            var origin = new PossibleReportMatchSourceDto(reportId, source.CaseId, evidenceId, source.SubmittedAt,
                gpsAvailable ? source.Latitude : null, gpsAvailable ? source.Longitude : null, accuracy, reasonCodes);
            if (!gpsAvailable)
                return new(200, Value: new(origin, "GPS_MISSING", radius, AlgorithmVersion, [], null));

            var rows = await repository.SearchAsync(projectId, source, radius, limit + 1, decoded?.After, ct);
            var items = rows.Take(limit).Select(ToItem).ToArray();
            string? next = null;
            if (rows.Length > limit)
            {
                var row = rows[limit - 1];
                next = cursors.Protect(JsonSerializer.Serialize(new Cursor(context,
                    new(row.DistanceMeters, row.TimeDeltaMilliseconds, row.ReportId))));
            }
            return new(200, Value: new(origin, "GPS_AVAILABLE", radius, AlgorithmVersion, items, next));
        }, token);
    }

    private static PossibleReportMatchItemDto ToItem(ReportMatchRow row)
    {
        var accuracy = row.AccuracyMeters >= 0 ? row.AccuracyMeters : null;
        return new(row.ReportId, row.CaseId, row.EvidenceId, row.SubmittedAt, row.Latitude, row.Longitude,
            accuracy, row.DistanceMeters, row.TimeDeltaMilliseconds / 1000d, "POSSIBLE_SAME_INCIDENT",
            accuracy is null ? ["WITHIN_RADIUS", "ACCURACY_UNAVAILABLE"] : ["WITHIN_RADIUS"]);
    }

    private sealed record SearchContext(string Algorithm, Guid Actor, Guid Project, Guid Report, Guid Evidence,
        Guid Case, string ReportVersion, string CaseVersion, int Radius, int Limit);

    private sealed record Cursor(SearchContext Context, ReportMatchPosition After);
}
