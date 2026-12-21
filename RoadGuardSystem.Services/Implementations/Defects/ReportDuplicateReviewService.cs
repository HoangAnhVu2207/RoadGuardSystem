using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.DTOs.Reports;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Reports;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Candidates;
using RoadGuardSystem.Services.Options;

namespace RoadGuardSystem.Services.Implementations.Defects;

public sealed class ReportDuplicateReviewService(
    IReportDuplicateReviewRepository repository, IProjectScopeGuard scope, IAnhHuyFactsRepository actors,
    IRoutingCursorCodec cursors, IConfiguration configuration) : IReportDuplicateReviewService
{
    private const string CursorKind = "report-link-suggestions-v1";

    public Task<ReportDuplicateReviewResult> ListAsync(Guid actorId, UserRoleCode role, Guid projectId,
        int limit, string? cursor, CancellationToken token)
    {
        if (role != UserRoleCode.ProjectManager) return Task.FromResult(new ReportDuplicateReviewResult(403, "access_forbidden"));
        if (!configuration.GetValue<bool>(ReportDuplicateReview.FeatureKey))
            return Task.FromResult(new ReportDuplicateReviewResult(404, "feature_disabled"));
        if (actorId == Guid.Empty || projectId == Guid.Empty || limit is < 1 or > 50 || cursor?.Length > 2048)
            return Task.FromResult(new ReportDuplicateReviewResult(400, "validation_error"));

        return repository.ReadConsistentlyAsync(async ct =>
        {
            if (!await actors.IsCurrentActorAsync(actorId, role, ct) ||
                await scope.AuthorizeAsync(actorId, role, projectId, ct) is null)
                return new ReportDuplicateReviewResult(403, "access_forbidden");
            ReportDuplicateReviewPosition? after = null;
            if (cursor is not null)
            {
                Cursor? decoded;
                try { decoded = JsonSerializer.Deserialize<Cursor>(cursors.Unprotect(cursor)); }
                catch (Exception error) when (error is CryptographicException or FormatException or JsonException)
                { return new(400, "validation_error"); }
                if (decoded?.After is null || decoded.Kind != CursorKind || decoded.ActorId != actorId ||
                    decoded.ProjectId != projectId || decoded.Limit != limit || decoded.After.SuggestionId == Guid.Empty)
                    return new(400, "validation_error");
                after = decoded.After;
            }

            var rows = await repository.ListAsync(projectId, limit + 1, after, ct);
            var next = rows.Length > limit
                ? cursors.Protect(JsonSerializer.Serialize(new Cursor(CursorKind, actorId, projectId, limit,
                    new(rows[limit - 1].CreatedAt, rows[limit - 1].SuggestionId)))) : null;
            return new(200, Value: new(rows.Take(limit).Select(ToItem).ToArray(), next));
        }, token);
    }

    private static ReportDuplicateReviewItemDto ToItem(ReportDuplicateReviewRow row)
        => new(row.SuggestionId,
            new(row.SourceReportId, row.SourceCaseId, row.SourceEvidenceId, Convert.ToBase64String(row.SourceCaseVersion), Convert.ToBase64String(row.SourceReportVersion)),
            new(row.CandidateReportId, row.CandidateCaseId, row.CandidateEvidenceId, Convert.ToBase64String(row.CandidateCaseVersion), Convert.ToBase64String(row.CandidateReportVersion)),
            row.DistanceMeters, row.TimeDeltaMilliseconds / 1000d, row.RadiusMeters,
            row.CandidateAccuracyMissing ? ["WITHIN_RADIUS", "ACCURACY_UNAVAILABLE"] : ["WITHIN_RADIUS"],
            "POSSIBLE_SAME_INCIDENT", row.AlgorithmVersion, row.CreatedAt);

    private sealed record Cursor(string Kind, Guid ActorId, Guid ProjectId, int Limit, ReportDuplicateReviewPosition After);
}

public sealed class ReportDuplicateScanService(
    IReportDuplicateReviewRepository repository, IConfiguration configuration, IOptions<ReportPossibleMatchesOptions> options,
    TimeProvider clock, ILogger<ReportDuplicateScanService> logger)
{
    private static readonly Action<ILogger, string, Exception?> ScanFailed = LoggerMessage.Define<string>(
        LogLevel.Warning, new EventId(6410, "ReportDuplicateScanFailed"), "Report duplicate scan failed with {FailureType}.");

    public async Task<bool> ProcessOneAsync(CancellationToken token)
    {
        if (!configuration.GetValue<bool>(ReportDuplicateReview.FeatureKey)) return false;
        var now = clock.GetUtcNow();
        var lease = await repository.ClaimAsync(now, TimeSpan.FromMinutes(2), token);
        if (lease is null) return false;
        try
        {
            await repository.ScanAsync(lease, now, options.Value.RadiusMeters, 20, token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            // Never log SQL parameters or private evidence metadata in background work.
            ScanFailed(logger, error.GetType().Name, null);
            await repository.FailAsync(lease, clock.GetUtcNow(), token);
        }
        return true;
    }
}
