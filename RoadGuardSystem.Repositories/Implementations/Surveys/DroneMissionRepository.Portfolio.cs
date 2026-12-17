using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class DroneMissionRepository
{
    private sealed record ProgressRow(Guid ProjectId, string? Plan, string? Clips, string? Proof);

    internal async Task<ILookup<Guid, bool>> ProgressAsync(Guid[] projectIds, DateTimeOffset? from,
        DateTimeOffset? to, CancellationToken token)
    {
        var projects = JsonSerializer.Serialize(projectIds);
        var rows = await db.Database.SqlQuery<ProgressRow>($"""
            SELECT m.ProjectId,
                CASE WHEN ready.Evaluate=1 THEN m.Snapshot END AS [Plan],
                CASE WHEN ready.Evaluate=1 THEN (
                    SELECT c.Id,c.LegId,c.VideoFileId,c.Generation,c.IsCurrent,c.State,c.Reason,c.Flown,c.VideoSha256
                    FROM dbo.DroneMissionClips c
                    WHERE c.MissionId=m.Id AND c.IsCurrent=1 AND c.State='PASSED' FOR JSON PATH
                ) END AS Clips,
                CASE WHEN ready.Evaluate=1 THEN (
                    SELECT p.ClipId,p.SectionId,p.SegmentId,p.StripId,p.FromM,p.ToM
                    FROM dbo.DroneStripConfirmations p JOIN dbo.DroneMissionClips c ON c.Id=p.ClipId
                    WHERE c.MissionId=m.Id AND c.IsCurrent=1 AND c.State='PASSED' FOR JSON PATH
                ) END AS Proof
            FROM dbo.DroneMissions m
            JOIN OPENJSON({projects}) WITH (Id uniqueidentifier '$') visible ON visible.Id=m.ProjectId
            CROSS APPLY (
                SELECT CASE WHEN m.State='ACCEPTED' AND NOT EXISTS (
                    SELECT 1 FROM dbo.DroneSupplementRequests r WHERE r.MissionId=m.Id AND r.IsOpen=1
                ) THEN 1 ELSE 0 END AS Evaluate
            ) ready
            WHERE m.State IN ('OFFERED','ACCEPTED')
                AND ({from} IS NULL OR m.AssignedAt>={from}) AND ({to} IS NULL OR m.AssignedAt<{to})
            """).ToArrayAsync(token);
        return rows.ToLookup(row => row.ProjectId, row =>
            row.Plan is not null && JsonSerializer.Deserialize<Snapshot>(row.Plan, Json) is { Cells.Length: > 0, Legs.Length: > 0 } snapshot &&
            Measure(snapshot, JsonSerializer.Deserialize<Clip[]>(row.Clips ?? "[]", Json)!, [],
                JsonSerializer.Deserialize<WidthConfirmation[]>(row.Proof ?? "[]", Json)!).Complete);
    }
}
