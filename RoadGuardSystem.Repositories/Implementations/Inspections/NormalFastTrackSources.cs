using Microsoft.EntityFrameworkCore;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

internal sealed record NormalFastTrackSource(Guid ResultId, Guid DefectId, Guid FileId, Guid SourceId,
    string Purpose, DateTimeOffset CapturedAt, double? Latitude, double? Longitude, double? AccuracyMeters);

internal static class NormalFastTrackSources
{
    internal static async Task<NormalFastTrackSource[]> ReadAsync(RoadGuardDbContext db, Guid project, Guid route,
        Guid[] defectIds, CancellationToken ct)
    {
        if (defectIds.Length == 0 || !await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.CrewTaskResults', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureSources', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureAdmissions', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureUploads', N'U') IS NOT NULL THEN 1 ELSE 0 END AS bit) AS [Value]
            """).SingleAsync(ct)) return [];

        return await db.Database.SqlQuery<NormalFastTrackSource>($"""
            SELECT r.Id AS ResultId, r.DefectId, proof.FileId, proof.SourceId, s.Purpose,
                s.CapturedAt, s.Latitude, s.Longitude, s.AccuracyMeters
            FROM dbo.CrewTaskResults r
            JOIN dbo.CrewTasks t ON t.Id=r.TaskId AND t.ProjectId=r.ProjectId
            CROSS APPLY OPENJSON(r.ResultJson, '$.evidenceRefs')
                WITH (FileId uniqueidentifier '$.fileId', SourceId uniqueidentifier '$.sourceId') proof
            JOIN dbo.CrewTaskCaptureUploads u ON u.FileId=proof.FileId
            JOIN dbo.CrewTaskCaptureAdmissions a ON a.Id=u.AdmissionId
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId AND s.OriginId=proof.SourceId
                AND s.ProjectId=r.ProjectId AND s.TaskId=r.TaskId AND s.AssignmentId=r.AssignmentId AND s.Round=r.Round
            WHERE r.ProjectId={project} AND t.RouteId={route} AND r.Kind='FAST_TRACK' AND r.State='TO_NORMAL'
                AND r.DefectId IS NOT NULL
            """).Where(source => defectIds.Contains(source.DefectId)).ToArrayAsync(ct);
    }
}
