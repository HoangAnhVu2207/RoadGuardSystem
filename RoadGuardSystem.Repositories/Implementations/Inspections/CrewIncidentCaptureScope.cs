using Microsoft.EntityFrameworkCore;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

internal static class CrewIncidentCaptureScope
{
    internal static async Task<bool> HasSchemaAsync(RoadGuardDbContext db, CancellationToken ct) =>
        await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN COL_LENGTH(N'dbo.CrewTaskIncidents', N'VerificationAttemptId') IS NOT NULL
                AND COL_LENGTH(N'dbo.CrewTaskIncidents', N'RequestedAt') IS NOT NULL
                AND COL_LENGTH(N'dbo.CrewTaskCaptureSources', N'Purpose') >= 17
                THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct) == 1;

    internal static Task<bool> IsOpenAttemptAsync(RoadGuardDbContext db, Guid projectId, Guid taskId,
        Guid? assignmentId, int round, Guid attemptId, DateTimeOffset capturedAt, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value]
            FROM dbo.CrewTaskIncidents WITH (HOLDLOCK)
            WHERE ProjectId={projectId} AND TaskId={taskId} AND AssignmentId={assignmentId} AND Round={round}
                AND VerificationAttemptId={attemptId} AND State='VERIFY_REQUIRED' AND RequestedAt<={capturedAt}
            """).AnyAsync(ct);
}
