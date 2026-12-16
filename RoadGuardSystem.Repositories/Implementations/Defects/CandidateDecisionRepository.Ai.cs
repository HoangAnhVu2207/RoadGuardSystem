using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Defects;
using RoadGuardSystem.BusinessObjects.Auditing;

namespace RoadGuardSystem.Repositories.Implementations.Defects;

public sealed partial class CandidateDecisionRepository
{
    // The mission producer is an optional integration. This reader never creates its schema.
    private static Task<bool> HasMissionFramesAsync(RoadGuardDbContext context, CancellationToken ct)
        => context.Database.SqlQueryRaw<bool>(
            "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.AiMissionFrames', N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync(ct);

    public static async Task<AiMissionFrame?> FindMissionFrameAsync(RoadGuardDbContext db, Guid project,
        Guid sourceId, Guid fileId, CancellationToken ct)
    {
        if (!await HasMissionFramesAsync(db, ct)) return null;
        return await db.Database.SqlQuery<AiMissionFrame>($"""
            SELECT m.* FROM dbo.AiMissionFrames m
            JOIN dbo.AIDetections d ON d.Id=m.CandidateId
            JOIN dbo.ProcessingJobs j ON j.Id=d.ProcessingJobId AND j.ProjectId=m.ProjectId
            WHERE m.ProjectId={project} AND m.SourceId={sourceId} AND m.FrameFileId={fileId}
            """).SingleOrDefaultAsync(ct);
    }

    public static Task<AcceptedAiFrame[]> AcceptedMissionFramesAsync(RoadGuardDbContext db,
        Guid project, Guid routeVersionId, CancellationToken ct) =>
        AcceptedMissionFramesAsync(db, project, [routeVersionId], ct);

    internal static async Task<AcceptedAiFrame[]> AcceptedMissionFramesAsync(RoadGuardDbContext db,
        Guid project, Guid[] routeVersionIds, CancellationToken ct)
    {
        if (routeVersionIds.Length == 0 || !await HasMissionFramesAsync(db, ct)) return [];
        var sectionIds = System.Text.Json.JsonSerializer.Serialize(routeVersionIds);
        return await db.Database.SqlQuery<AcceptedAiFrame>($"""
            SELECT l.DefectId, m.CandidateId, m.SourceId, m.FrameFileId, m.FrameFileVersion,
                   m.Latitude, m.Longitude, m.AccuracyMeters, m.RowVersion,
                   CAST(CASE WHEN f.SourceAIDetectionId=m.CandidateId THEN 1 ELSE 0 END AS bit) AS IsOrigin
            FROM dbo.AiMissionFrames m
            JOIN dbo.AIDetections d ON d.Id=m.CandidateId
            JOIN dbo.ProcessingJobs j ON j.Id=d.ProcessingJobId AND j.ProjectId=m.ProjectId
            JOIN dbo.DefectSourceLinks l ON l.SourceKind=2 AND l.AIDetectionSourceId=m.CandidateId
                AND l.ProjectId=m.ProjectId AND l.EndedAt IS NULL
            JOIN dbo.CandidateSourceHeads h ON h.SourceKind=l.SourceKind AND h.SourceId=l.SourceId
                AND h.ProjectId=l.ProjectId AND h.DecisionId=l.DecisionId
            JOIN dbo.Defects f ON f.Id=l.DefectId AND f.ProjectId=m.ProjectId AND f.RoadSectionVersionId=m.RouteVersionId
            JOIN OPENJSON({sectionIds}) WITH (Id uniqueidentifier '$') sections ON sections.Id=m.RouteVersionId
            WHERE m.ProjectId={project} AND f.Status={(byte)DefectStatus.Verified}
            """).ToArrayAsync(ct);
    }

    public async Task<AiMissionFrame[]> PendingFramesAsync(Guid project, Guid mission, Guid? after, int limit, CancellationToken ct)
    {
        if (!await HasMissionFramesAsync(db, ct)) throw new CaseWorkflowException(409, "source_not_ready");
        return await db.Database.SqlQuery<AiMissionFrame>($"""
            SELECT TOP ({limit}) m.* FROM dbo.AiMissionFrames m
            JOIN dbo.AIDetections d ON d.Id=m.CandidateId
            JOIN dbo.ProcessingJobs j ON j.Id=d.ProcessingJobId AND j.ProjectId=m.ProjectId
            WHERE m.ProjectId={project} AND m.MissionId={mission} AND ({after} IS NULL OR m.CandidateId>{after})
                AND NOT EXISTS (SELECT 1 FROM dbo.CandidateSourceHeads h WHERE h.SourceKind=2 AND h.SourceId=m.CandidateId)
            ORDER BY m.CandidateId
            """).ToArrayAsync(ct);
    }

    public async Task<AiMissionFrame> LockMissionFrameAsync(Guid project, Guid candidate, CancellationToken ct)
    {
        if (!await HasMissionFramesAsync(db, ct)) throw new CaseWorkflowException(409, "source_not_ready");
        return await db.Database.SqlQuery<AiMissionFrame>($"""
            SELECT m.* FROM dbo.AiMissionFrames m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.AIDetections d ON d.Id=m.CandidateId
            JOIN dbo.ProcessingJobs j ON j.Id=d.ProcessingJobId AND j.ProjectId=m.ProjectId
            WHERE m.ProjectId={project} AND m.CandidateId={candidate}
            """).SingleOrDefaultAsync(ct) ?? throw new CaseWorkflowException(404, "not_found");
    }

    public async Task<AiLinkTarget> LockAiTargetAsync(Guid project, Guid route, Guid target, CancellationToken ct)
    {
        var row = await db.Defects.FromSqlInterpolated(
            $"SELECT * FROM dbo.Defects WITH (UPDLOCK,HOLDLOCK) WHERE Id={target} AND ProjectId={project} AND RoadSectionVersionId={route}")
            .AsNoTracking().Select(d => new { d.Status, d.Severity, Version = EF.Property<byte[]>(d, "RowVersion") })
            .SingleOrDefaultAsync(ct) ?? throw new CaseWorkflowException(404, "not_found");
        if (row.Status != DefectStatus.Verified || row.Severity == DefectSeverity.Unknown || !Enum.IsDefined(row.Severity))
            throw new CaseWorkflowException(409, "source_conflict");
        return new(Convert.ToBase64String(row.Version), row.Severity);
    }

    public async Task ConfirmAiDefectAsync(Guid actor, Guid defectId, AiMissionFrame frame, string reason, Guid? correlation, CancellationToken ct)
    {
        var defect = await db.Defects.SingleAsync(d => d.Id == defectId && d.ProjectId == frame.ProjectId &&
            d.SourceAIDetectionId == frame.CandidateId && d.RoadSectionVersionId == frame.RouteVersionId, ct);
        // The evidence ID is distinct from the file, candidate and public source IDs.
        db.DefectVerificationLogs.Add(defect.DecideFromExistingEvidence(DefectVerificationAction.Confirm,
            [frame.EvidenceId], [frame.EvidenceId], actor, reason));
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), actor, DateTimeOffset.UtcNow, "defect_verified",
            "Defect", defectId, null, System.Text.Json.JsonSerializer.Serialize(new { defectId }), reason,
            "b4.ai.decision", correlation, ["defectId"]));
        await db.SaveChangesAsync(ct);
    }
}
