using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Cases;

internal static class ReporterRepairProgress
{
    internal static async Task<Guid[]> ReadDefectsAsync(RoadGuardDbContext db, Guid report, CancellationToken ct)
    {
        if (await ReporterVerificationPoint.IsAvailableAsync(db, ct))
        {
            var points = await (from point in db.Set<ReporterVerificationPoint>()
                                join link in db.Set<HuyCaseReportLink>() on point.CaseId equals link.CaseId
                                where point.ReportId == report && link.ReportId == report && link.EndedAt == null
                                select new { point.Id, point.ProjectId, point.CaseId }).ToArrayAsync(ct);
            if (points.Length > 0)
            {
                var sources = await B4FieldSources.ReadAsync(db, points[0].ProjectId, points.Select(p => p.Id).ToArray(), ct);
                // A missing or unresolved point must never shrink a denominator into a false completion.
                if (sources.Length != points.Length || sources.Any(s => s.ReportId != report || s.CaseId != points[0].CaseId ||
                    s.BlockedReason is not null || s.Outcome is not ("CONFIRMED" or "NO_DEFECT") ||
                    (s.Outcome == "CONFIRMED") != s.DefectId.HasValue)) return [];
                return sources.Where(s => s.DefectId.HasValue).Select(s => s.DefectId!.Value).Distinct().Order().ToArray();
            }
        }
        // Legacy reports without verification points retain their candidate lineage.
        var legacy = await (from head in db.Set<HuyCandidateSourceHead>()
                            join link in db.Set<HuyDefectSourceLink>() on head.DecisionId equals link.DecisionId
                            where head.SourceKind == CandidateSourceKind.Report && head.SourceId == report &&
                                link.SourceKind == CandidateSourceKind.Report && link.SourceId == report && link.EndedAt == null
                            select link.DefectId).Distinct().ToArrayAsync(ct);
        return legacy.Order().ToArray();
    }

    internal const string CompletionEvent = "report.repair_completed.v1";

    internal static async Task NotifyCompletionAsync(RoadGuardDbContext db, Guid reportId, Guid publicationId,
        DateTimeOffset now, Guid? correlation, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Completion requires the publication transaction.");
        var owner = await db.Reports.Where(r => r.Id == reportId).Select(r => r.ReporterUserId).SingleAsync(ct);
        if (await db.Notifications.AnyAsync(n => n.RecipientUserId == owner && n.SourceEntityType == "Report" &&
            n.SourceEntityId == reportId && n.EventType == CompletionEvent, ct)) return;
        var id = Guid.NewGuid();
        db.Notifications.Add(Notification.Create(id, owner, "Report", reportId, CompletionEvent, "Repairs completed",
            "Repairs for your report have been accepted.", now));
        db.OutboxMessages.Add(OutboxMessage.Create(id, CompletionEvent, now, correlation,
            JsonSerializer.Serialize(new { publicationId, reportId, recipientUserId = owner })));
    }

    internal static Task<bool> HasNoDefectConclusionAsync(RoadGuardDbContext db, Guid caseId, CancellationToken ct)
        => db.Set<CaseConclusion>().Where(row => EF.Property<Guid>(row, "CaseId") == caseId)
            .OrderByDescending(row => row.ConcludedAt).ThenByDescending(row => row.Id)
            .Select(row => row.Outcome == CaseConclusionOutcome.NoDefect).FirstOrDefaultAsync(ct);

    internal static async Task<Progress?> PublishedAsync(RoadGuardDbContext db, Guid reportId, CancellationToken ct)
    {
        var latest = await (from recipient in db.Set<HuyPublicationRecipient>()
                            join publication in db.Set<CasePublication>() on recipient.PublicationId equals publication.Id
                            where recipient.ReportId == reportId && recipient.RepairProgressStatus != null
                            orderby publication.PublishedAt descending, publication.Id descending
                            select new { publication, recipient.RepairProgressStatus, recipient.RepairAcceptanceFingerprint })
            .AsNoTracking().FirstOrDefaultAsync(ct);
        if (latest is null) return null;
        var project = await (from link in db.Set<HuyCaseReportLink>()
                             join incident in db.IncidentCases on link.CaseId equals incident.Id
                             where link.ReportId == reportId && link.EndedAt == null && link.CaseId == latest.publication.CaseId
                             select incident.ProjectId).SingleOrDefaultAsync(ct);
        return await ValidateAsync(db, reportId, project, latest.publication, latest.RepairProgressStatus!,
            latest.RepairAcceptanceFingerprint, ct);
    }

    internal static async Task<Progress?> ValidateAsync(RoadGuardDbContext db, Guid reportId, Guid? project,
        CasePublication publication, string status, string? fingerprint, CancellationToken ct)
    {
        if (project is null || await HasNoDefectConclusionAsync(db, publication.CaseId, ct)) return null;
        var defects = await ReadDefectsAsync(db, reportId, ct);
        if (!defects.SequenceEqual(publication.DefectIds.Order())) return null;
        var current = await ResolveAsync(db, project.Value, defects, ct);
        if (current?.Status == status && current.AcceptanceFingerprint == fingerprint) return current;

        // Keep the last published H4 milestone visible until PM publishes completion.
        // A B4 field report must still match the full current proof and denominator.
        if (status != "IN_PROGRESS" || defects.Length != 1 || current is not
            { UsesLegacyRepairItemsOnly: true, Status: "IN_PROGRESS" or "ACCEPTED" })
            return null;
        string[] publishedStatuses = ["IN_PROGRESS"];
        if (fingerprint is not null && fingerprint != ProgressFingerprint(publishedStatuses, [])) return null;
        if (await ReporterVerificationPoint.IsAvailableAsync(db, ct) &&
            await db.Set<ReporterVerificationPoint>().AnyAsync(p => p.ReportId == reportId, ct))
            return null;
        return new(status, fingerprint, publishedStatuses);
    }

    internal static async Task<Progress?> ResolveAsync(RoadGuardDbContext db, Guid project, Guid[] defects, CancellationToken ct)
    {
        if (defects.Length == 0 || await db.Defects.CountAsync(row => defects.Contains(row.Id) &&
            row.ProjectId == project && (row.Status == DefectStatus.Verified || row.Status == DefectStatus.Resolved ||
                row.Status == DefectStatus.Closed), ct) != defects.Length)
            return null;

        return await ResolveObligationsAsync(db, project, defects, ct);
    }

    internal static async Task<bool> HasAcceptedRepairAsync(RoadGuardDbContext db, Guid project, Guid defect, CancellationToken ct)
        => (await ResolveObligationsAsync(db, project, [defect], ct))?.Status == "ACCEPTED";

    private static async Task<Progress?> ResolveObligationsAsync(RoadGuardDbContext db, Guid project, Guid[] defects, CancellationToken ct)
    {
        var obligations = await db.Set<RepairObligation>().AsNoTracking()
            .Where(row => defects.Contains(row.DefectId) && row.Kind == RepairObligationKind.FormalRepair && row.Mandatory)
            .Select(row => new
            {
                row.Id,
                row.DefectId,
                row.ProjectId,
                row.CurrentRepairItemId,
                row.EffectiveResolutionDecisionId,
                row.EffectiveResolutionHeadDecisionId,
                Owner = db.Set<ObligationResponsibility>().Where(owner => owner.ObligationId == row.Id)
                    .Select(owner => (Guid?)owner.CurrentProjectId).SingleOrDefault()
            }).ToArrayAsync(ct);
        if (obligations.Any(row => row.ProjectId != project || (row.Owner ?? row.ProjectId) != project))
            return null;

        var obligationIds = obligations.Select(row => row.Id).ToArray();
        var required = obligations.ToLookup(row => row.DefectId);
        var normal = (await NormalRepairAcceptance.ReadAsync(db, project, defects, ct))
            .Where(proof => !required.Contains(proof.DefectId) ||
                required[proof.DefectId].Any(obligation => obligation.Id == proof.ObligationId)).ToArray();
        var acceptedNormalObligations = normal.Where(proof => proof.ObligationId.HasValue)
            .Select(proof => proof.ObligationId!.Value).ToHashSet();
        var rows = await db.Set<RepairItem>().AsNoTracking().Where(item => obligationIds.Contains(item.ObligationId))
            .Select(item => new
            {
                item.Id,
                item.ProjectId,
                item.DefectId,
                item.ObligationId,
                item.Mode,
                item.State,
                item.EffectiveDecisionId,
                Started = db.Set<RepairExecutionStart>().Any(start => start.Id == item.CurrentExecutionStartId &&
                    start.ProjectId == item.ProjectId && start.ItemId == item.Id),
                Accepted = db.Set<RepairDecision>().Any(decision => decision.Id == item.EffectiveDecisionId &&
                    decision.ItemId == item.Id && decision.ObligationId == item.ObligationId &&
                    decision.DefectId == item.DefectId && decision.Mode == item.Mode &&
                    decision.Result == RepairPresentationState.Confirmed &&
                    decision.Role == (item.Mode == RepairMode.Normal ? UserRoleCode.Supervisor : UserRoleCode.ProjectManager))
            }).ToArrayAsync(ct);

        var byObligation = rows.ToLookup(row => row.ObligationId);
        var confirmed = new List<Guid>(obligations.Length);
        var started = new HashSet<Guid>();
        var acceptedByDefect = new Dictionary<Guid, int>();
        foreach (var obligation in obligations)
        {
            var items = byObligation[obligation.Id];
            if (obligation.CurrentRepairItemId is not Guid pin)
            {
                if (items.Any() || obligation.EffectiveResolutionHeadDecisionId is not null) return null;
                if (acceptedNormalObligations.Contains(obligation.Id))
                {
                    started.Add(obligation.DefectId);
                    acceptedByDefect[obligation.DefectId] = acceptedByDefect.GetValueOrDefault(obligation.DefectId) + 1;
                }
                continue;
            }
            var item = items.SingleOrDefault(row => row.Id == pin);
            if (item is null || item.ProjectId != project || item.DefectId != obligation.DefectId ||
                item.State == RepairItemState.Cancelled || (item.State >= RepairItemState.InProgress && !item.Started))
                return null;

            if (item.Started) started.Add(obligation.DefectId);
            if (item.Started && item.State == RepairItemState.Confirmed && item.Accepted &&
                item.EffectiveDecisionId is Guid decision && decision == obligation.EffectiveResolutionDecisionId &&
                decision == obligation.EffectiveResolutionHeadDecisionId)
            {
                confirmed.Add(decision);
                acceptedByDefect[obligation.DefectId] = acceptedByDefect.GetValueOrDefault(obligation.DefectId) + 1;
            }
        }

        var fastTrack = await ReadFastTrackAsync(db, project, defects.Where(id => !required.Contains(id)).ToArray(), ct);
        var completed = fastTrack.Select(proof => proof.DefectId).ToHashSet();
        completed.UnionWith(normal.Where(proof => !required.Contains(proof.DefectId)).Select(proof => proof.DefectId));
        foreach (var (id, count) in acceptedByDefect)
            if (count == required[id].Count()) completed.Add(id);
        var statuses = defects.Order().Select(id => completed.Contains(id) ? "COMPLETED" :
            started.Contains(id) ? "IN_PROGRESS" : "NOT_STARTED").ToArray();
        var status = statuses.All(s => s == "COMPLETED") ? "ACCEPTED" :
            started.Count > 0 || completed.Count > 0 ? "IN_PROGRESS" : "NOT_STARTED";
        var decisions = confirmed.Order().ToArray();
        // Retain legacy full-acceptance hashes. Partial publications also pin the exact public subset.
        var fingerprint = status switch
        {
            _ when normal.Length > 0 => Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new { statuses, decisions, fastTrack, normal }))),
            _ when fastTrack.Length > 0 => Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new { statuses, decisions, fastTrack }))),
            "ACCEPTED" => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(decisions))),
            "IN_PROGRESS" => ProgressFingerprint(statuses, decisions),
            _ => null
        };
        var usesLegacyRepairItemsOnly = normal.Length == 0 && fastTrack.Length == 0 &&
            obligations.Length == 1 && obligations[0].CurrentRepairItemId.HasValue;
        var publicRepairIds = normal.Select(row => row.RepairResultId).Concat(fastTrack.Select(row => row.ResultId))
            .Distinct().Order().ToArray();
        return new(status, fingerprint, statuses, usesLegacyRepairItemsOnly, publicRepairIds);
    }

    private static string ProgressFingerprint(string[] statuses, Guid[] decisions)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { statuses, decisions })));

    private sealed record FastTrackReview(Guid DefectId, Guid PointId, Guid SourceId, Guid ResultId,
        long Version, Guid ActorId, DateTimeOffset ReviewedAt, string SourceVersion, byte[] EvidenceHash, Guid PackageId);

    private static async Task<FastTrackReview[]> ReadFastTrackAsync(RoadGuardDbContext db, Guid project,
        Guid[] defects, CancellationToken ct)
    {
        if (defects.Length == 0 ||
            !await db.Database.SqlQueryRaw<bool>("""
                SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.NormalRepairPackages', N'U') IS NOT NULL
                    AND OBJECT_ID(N'dbo.CrewTasks', N'U') IS NOT NULL
                    AND OBJECT_ID(N'dbo.CrewTaskResults', N'U') IS NOT NULL
                    AND OBJECT_ID(N'dbo.CrewTaskResultReviews', N'U') IS NOT NULL
                    AND OBJECT_ID(N'dbo.CrewTaskLocalDefects', N'U') IS NOT NULL THEN 1 ELSE 0 END AS bit) AS [Value]
                """).SingleAsync(ct)) return [];

        var independent = await db.Database.SqlQuery<FastTrackReview>($"""
            SELECT r.DefectId, r.PointId, r.Id AS SourceId, r.Id AS ResultId, r.[Version], v.ActorId, v.ReviewedAt,
                CAST('' AS nvarchar(1)) AS SourceVersion, HASHBYTES('SHA2_256',r.ResultJson) AS EvidenceHash, p.Id AS PackageId
            FROM dbo.CrewTaskResults r
            JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.Id=r.TaskId
                AND t.AssignmentId=r.AssignmentId AND t.Round=r.Round AND t.State IN ('ACCEPTED','COMPLETED')
            JOIN dbo.CrewTaskResultReviews v ON v.ResultId=r.Id AND v.[Version]=r.[Version] AND v.Decision='ACCEPT'
            JOIN dbo.NormalRepairPackages p ON p.ProjectId=r.ProjectId AND p.RouteId=t.RouteId AND p.State='CLOSED'
                AND p.ClosedAt>=v.ReviewedAt
            JOIN dbo.NormalRepairPlanRevisions pr ON pr.Id=p.CurrentRevisionId AND pr.PackageId=p.Id AND pr.State='APPROVED'
            WHERE r.ProjectId={project} AND r.Kind='FAST_TRACK' AND r.State='ACCEPTED'
                AND r.DefectId IS NOT NULL AND r.PointId IS NOT NULL AND r.VerificationTargetId IS NULL
                AND EXISTS (SELECT 1 FROM OPENJSON(pr.FastTrackResultIds) j WHERE TRY_CONVERT(uniqueidentifier,j.[value])=r.Id)
            """).Where(r => defects.Contains(r.DefectId)).ToArrayAsync(ct);
        if (!await ReporterVerificationPoint.IsAvailableAsync(db, ct)) return independent;

        var reviews = await db.Database.SqlQuery<FastTrackReview>($"""
            SELECT l.DefectId, l.PointId, s.Id AS SourceId, r.Id AS ResultId, r.[Version], v.ActorId, v.ReviewedAt,
                l.SourceVersion, HASHBYTES('SHA2_256',r.ResultJson) AS EvidenceHash, p.Id AS PackageId
            FROM dbo.PointDefectLinks l
            JOIN dbo.ReporterFieldSources s ON s.PointId=l.PointId AND s.ResultId=l.ResultId AND s.RouteId=l.RouteId
            JOIN dbo.CrewTaskResults r ON r.Id=s.ResultId AND r.ProjectId=l.ProjectId AND r.TaskId=s.TaskId
                AND r.AssignmentId=s.AssignmentId AND r.Round=s.Round AND r.PointId=s.PointId AND r.VerificationTargetId=s.PointId
            JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.Id=r.TaskId AND t.RouteId=s.RouteId
                AND t.AssignmentId=r.AssignmentId AND t.Round=r.Round AND t.Kind='FIELD' AND t.State IN ('ACCEPTED','COMPLETED')
            JOIN dbo.CrewTaskResultReviews v ON v.ResultId=r.Id AND v.[Version]=r.[Version]
            JOIN dbo.NormalRepairPackages p ON p.ProjectId=r.ProjectId AND p.RouteId=t.RouteId AND p.State='CLOSED'
                AND p.ClosedAt>=v.ReviewedAt
            JOIN dbo.NormalRepairPlanRevisions pr ON pr.Id=p.CurrentRevisionId AND pr.PackageId=p.Id AND pr.State='APPROVED'
            WHERE l.ProjectId={project} AND l.EndedAt IS NULL AND s.Kind='FAST_TRACK' AND s.State='ACCEPTED'
                AND r.Kind='FAST_TRACK' AND r.State='ACCEPTED' AND v.Decision='ACCEPT'
                AND EXISTS (SELECT 1 FROM OPENJSON(pr.FastTrackResultIds) j WHERE TRY_CONVERT(uniqueidentifier,j.[value])=r.Id)
                AND NOT EXISTS (SELECT 1 FROM dbo.CrewTaskResultReviews newer
                    WHERE newer.ResultId=r.Id AND newer.[Version]>v.[Version])
                AND (SELECT COUNT(*) FROM OPENJSON(r.ResultJson,'$.evidenceRefs')) = (SELECT COUNT(*) FROM OPENJSON(s.EvidenceJson))
                AND NOT EXISTS (
                    SELECT TRY_CONVERT(uniqueidentifier,JSON_VALUE(pin.value,'$.FileId')) FROM OPENJSON(s.EvidenceJson) pin
                    EXCEPT
                    SELECT TRY_CONVERT(uniqueidentifier,JSON_VALUE(photo.value,'$.fileId')) FROM OPENJSON(r.ResultJson,'$.evidenceRefs') photo)
                AND (r.DefectId IS NULL OR r.DefectId=l.DefectId OR
                    (NOT EXISTS (SELECT 1 FROM dbo.Defects d WHERE d.Id=r.DefectId) AND EXISTS
                        (SELECT 1 FROM dbo.CrewTaskLocalDefects reserved WHERE reserved.TaskId=r.TaskId
                            AND reserved.AssignmentId=r.AssignmentId AND reserved.LocalDefectId=r.LocalDefectId
                            AND reserved.DefectId=r.DefectId)))
            """).Where(r => defects.Contains(r.DefectId)).ToArrayAsync(ct);
        if (reviews.Length == 0) return independent;

        // Reuse W10's live report, assignment head, link and verified upload checks, including shared defects.
        var sources = await B4FieldSources.ReadAsync(db, project, reviews.Select(r => r.PointId).ToArray(), ct);
        var current = sources.Where(s => s.BlockedReason is null && s.Outcome == "CONFIRMED").ToDictionary(s => s.SourceRowId);
        return reviews.Where(r => current.TryGetValue(r.SourceId, out var s) && s.DefectId == r.DefectId &&
                s.ResultId == r.ResultId && s.Version.Split('.')[0] == r.SourceVersion.Split('.')[0])
            .Select(r => r with { SourceVersion = current[r.SourceId].Version })
            .Concat(independent)
            .OrderBy(r => r.DefectId).ThenBy(r => r.ResultId).ToArray();
    }


    internal sealed record Progress(string Status, string? AcceptanceFingerprint, string[] ItemStatuses,
        bool UsesLegacyRepairItemsOnly = false, Guid[]? PublicRepairResultIds = null);
}
