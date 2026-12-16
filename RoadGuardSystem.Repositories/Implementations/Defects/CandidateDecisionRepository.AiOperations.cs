using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Defects;

namespace RoadGuardSystem.Repositories.Implementations.Defects;

public sealed partial class CandidateDecisionRepository
{
    public async Task<AiMissionFrame[]> SearchMissionFramesAsync(Guid project, Guid? mission, string? search,
        Guid? after, int limit, CancellationToken ct)
    {
        if (!await HasMissionFramesAsync(db, ct) ||
            !await db.Database.SqlQueryRaw<bool>("""
                SELECT CAST(CASE WHEN COL_LENGTH(N'dbo.AiMissionFrames', N'FrameFileVersion') IS NULL OR
                    OBJECT_ID(N'dbo.DroneMissions', N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
                """).SingleAsync(ct))
            throw new CaseWorkflowException(409, "source_not_ready");

        var frames = db.Database.SqlQuery<AiMissionFrame>($"""
            SELECT m.* FROM dbo.AiMissionFrames m
            JOIN dbo.DroneMissions mission ON mission.Id=m.MissionId AND mission.ProjectId=m.ProjectId
            JOIN dbo.AIDetections d ON d.Id=m.CandidateId
            JOIN dbo.ProcessingJobs j ON j.Id=d.ProcessingJobId AND j.ProjectId=m.ProjectId
            WHERE m.ProjectId={project}
            """);
        if (mission is { } id) frames = frames.Where(frame => frame.MissionId == id);
        if (after is { } position) frames = frames.Where(frame => frame.CandidateId.CompareTo(position) > 0);
        if (Guid.TryParseExact(search, "D", out var exact) || Guid.TryParseExact(search, "N", out exact))
            frames = frames.Where(frame => frame.CandidateId == exact || frame.SourceId == exact);
        else if (search is not null)
        {
            var key = search.Replace("-", "");
            frames = frames.Where(frame => key != "" &&
                (EF.Functions.Collate(frame.CandidateId.ToString().Replace("-", ""), "Latin1_General_100_CI_AS").Contains(key) ||
                 EF.Functions.Collate(frame.SourceId.ToString().Replace("-", ""), "Latin1_General_100_CI_AS").Contains(key)) ||
                db.AIDetections.Any(d => d.Id == frame.CandidateId && d.DefectTypeCode != null &&
                    EF.Functions.Collate(d.DefectTypeCode, "Latin1_General_100_CI_AS").Contains(search)));
        }

        return await frames.OrderBy(frame => frame.CandidateId).Take(limit).ToArrayAsync(ct);
    }

    public async Task<AiMissionClipPin?> ReadMissionClipAsync(Guid project, Guid mission, Guid sourceVideoFileId,
        Guid sectionVersionId, CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN COL_LENGTH(N'dbo.DroneMissionClips', N'VideoSha256') IS NULL OR
                COL_LENGTH(N'dbo.DroneMissions', N'Snapshot') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync(ct)) return null;

        // Match the exact video identity from immutable producer facts. Two generations can never be disambiguated
        // by the current flag. The source must match exactly one persisted clip on its mission and snapshotted leg.
        var rows = await db.Database.SqlQuery<AiMissionClipPin>($"""
            SELECT TOP (2) c.Id AS ClipId,c.LegId,c.Generation,c.IsCurrent,
                JSON_VALUE(m.Snapshot,'$.route.geometryVersion') AS MissionGeometryVersion
            FROM dbo.DroneMissionClips c JOIN dbo.DroneMissions m ON m.Id=c.MissionId
            JOIN dbo.Files f ON f.Id=c.VideoFileId AND f.Checksum=c.VideoSha256
            WHERE m.ProjectId={project} AND m.Id={mission} AND c.VideoFileId={sourceVideoFileId}
              AND EXISTS (SELECT 1 FROM OPENJSON(m.Snapshot,'$.legs') WITH (LegId uniqueidentifier '$.legId') leg
                    WHERE leg.LegId=c.LegId)
              AND EXISTS (SELECT 1 FROM OPENJSON(m.Snapshot,'$.route.sections')
                    WITH (SectionVersionId uniqueidentifier '$.roadSectionVersionId') section
                    WHERE section.SectionVersionId={sectionVersionId})
            """).ToArrayAsync(ct);
        return rows.Length == 1 ? rows[0] : null;
    }
}