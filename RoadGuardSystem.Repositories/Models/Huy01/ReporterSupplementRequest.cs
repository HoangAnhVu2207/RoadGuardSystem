using Microsoft.EntityFrameworkCore;

namespace RoadGuardSystem.Repositories.Models.Huy01;

public sealed class ReporterSupplementRequest
{
    public const string NotificationEvent = "report.supplement_requested.v1";
    public Guid Id { get; init; }
    public Guid CaseId { get; init; }
    public Guid ReportId { get; init; }
    public Guid ActorId { get; init; }
    public required string ReasonCode { get; init; }
    public required string Message { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
    public DateTimeOffset? FulfilledAt { get; set; }
    public Guid? SupplementId { get; set; }

    // Legacy report commands must remain usable before the additive schema rollout.
    public static Task<bool> IsAvailableAsync(RoadGuardDbContext db, CancellationToken ct)
        => db.Database.SqlQueryRaw<bool>("SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.ReporterSupplementRequests', N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]")
            .SingleAsync(ct);
}
