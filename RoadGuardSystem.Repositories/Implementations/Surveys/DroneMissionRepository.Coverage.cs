using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Surveys;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class DroneMissionRepository
{
    private sealed record Clip(Guid Id, Guid LegId, Guid VideoFileId, int Generation,
        bool IsCurrent, string State, string? Reason, string? Flown, string VideoSha256);
    private sealed record WidthConfirmation(Guid ClipId, Guid SectionId, Guid SegmentId, string StripId, decimal FromM, decimal ToM);
    private sealed record Supplement(Guid LegId, string Action, string Reason, Guid? PreviousClipId);
    private sealed record ClipStatus(Guid LegId, Guid ClipId, string State,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Reason);
    private sealed record WidthReview(Guid ReviewId, Guid ClipId, Guid LegId, Guid SectionId, Guid SegmentId,
        string StripId, decimal FromM, decimal ToM);
    private sealed record MissingInterval(string StripId, decimal FromM, decimal ToM);
    private sealed record MissionCoverage(Snapshot Snapshot, Clip[] Clips, Supplement[] Requests, DroneCoverageResult Coverage)
    {
        public bool Complete => Coverage.Complete && Requests.Length == 0;

        public WidthReview[] Reviews() => Coverage.PendingWidth.Select(pending =>
        {
            var leg = Clips.Single(clip => clip.Id == pending.ClipId).LegId;
            var id = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(pending, Json));
            return new WidthReview(new Guid(id.AsSpan(0, 16)), pending.ClipId, leg, pending.Cell.SectionId,
                pending.Cell.SegmentId, pending.Cell.StripId, pending.Range.FromM, pending.Range.ToM);
        }).ToArray();

        public MissingInterval[] Missing() => Coverage.Cells.GroupBy(cell => cell.Cell.StripId, StringComparer.Ordinal)
            .SelectMany(strip => DroneCoverage.Union(strip.SelectMany(cell => cell.Missing))
                .Select(range => new MissingInterval(strip.Key, range.FromM, range.ToM))).ToArray();

        public ClipStatus[] Statuses() => Clips.Select(Status).ToArray();

        public object[] OperatorClips() => Clips.Select(clip =>
        {
            var status = Status(clip);
            return (object)new
            {
                status.LegId,
                status.ClipId,
                status.State,
                status.Reason,
                videoFileId = clip.IsCurrent ? clip.VideoFileId : (Guid?)null
            };
        }).ToArray();

        private ClipStatus Status(Clip clip)
        {
            var request = Requests.SingleOrDefault(item => item.PreviousClipId == clip.Id);
            return request is null ? new ClipStatus(clip.LegId, clip.Id, clip.State, clip.Reason) :
                new ClipStatus(clip.LegId, clip.Id, "SUPPLEMENT_REQUIRED", request.Reason);
        }
    }

    public Task<DroneMissionResult> ReadAsync(DroneMissionActor actor, Guid project, Guid mission, CancellationToken ct)
        => Transaction(async token =>
        {
            var row = await AuthorizedMission(actor, project, mission, token);
            var data = await Measure(row, token);
            var droneName = await DroneName(row, token);
            var isLate = Late(row.State, row.DueAt, row.FirstSubmittedAt, clock.GetUtcNow());
            var missingLegIds = data.Coverage.MissingLegIds;
            var routeCode = await DisplayCodes.GetAsync(db, "ROUTE", DisplayCodes.ChildKey(project, row.RouteId), token);
            var legCodes = await DisplayCodes.MapAsync(db, "LEG",
                data.Snapshot.Legs.Select(leg => DisplayCodes.ChildKey(mission, leg.LegId)), token);
            var legs = DisplayLegs(mission, data.Snapshot.Legs, legCodes);
            var version = Version(row);
            if (actor.Role == UserRoleCode.DroneOperator)
                return new(200, new
                {
                    missionId = row.Id,
                    missionCode = await DisplayCodes.GetAsync(db, "MISSION", row.Id, token),
                    row.RouteId,
                    row.State,
                    version,
                    row.DeclineReason,
                    row.DroneId,
                    droneName,
                    row.AssignedAt,
                    row.DueAt,
                    row.AcceptedAt,
                    row.FirstSubmittedAt,
                    isLate,
                    legs,
                    routeCode,
                    data.Snapshot.PlanMode,
                    route = SnapshotRoute(data.Snapshot.Route),
                    missingLegIds,
                    clips = data.OperatorClips(),
                    uploadTargetId = row.Id,
                    supplements = data.Requests.Select(request => new
                    {
                        request.LegId,
                        request.Action,
                        request.Reason,
                        replacesClipId = request.PreviousClipId
                    }).ToArray()
                }, version);

            var coverage = data.Coverage.Cells.GroupBy(cell => (cell.Cell.SectionId, cell.Cell.StripId))
                .Select(group => new
                {
                    group.Key.SectionId,
                    group.Key.StripId,
                    coveredM = group.Sum(cell => cell.CoveredM),
                    requiredM = group.Sum(cell => cell.Cell.Range.LengthM)
                }).ToArray();
            return new(200, new
            {
                missionId = row.Id,
                missionCode = await DisplayCodes.GetAsync(db, "MISSION", row.Id, token),
                row.RouteId,
                row.State,
                version,
                row.DeclineReason,
                row.OperatorId,
                row.DroneId,
                droneName,
                row.AssignedAt,
                row.DueAt,
                row.AcceptedAt,
                row.FirstSubmittedAt,
                isLate,
                route = SnapshotRoute(data.Snapshot.Route),
                legs,
                routeCode,
                data.Snapshot.PlanMode,
                missingLegIds,
                coverage,
                clips = data.Clips.Where(clip => clip.IsCurrent).Select(clip => new
                {
                    clipId = clip.Id,
                    clip.LegId,
                    clip.VideoFileId,
                    clip.State,
                    clip.Reason,
                    gpsState = GpsState(clip),
                    qualityState = QualityState(clip)
                }).ToArray(),
                missingIntervals = data.Missing(),
                aiState = await AiState(project, mission, data.Snapshot.Legs.Length, token),
                data.Coverage.RoadCoveredM,
                data.Coverage.RoadWidthCoveredM,
                pendingStripReviews = data.Reviews(),
                data.Complete
            }, version);
        }, ct);

    private async Task<string> AiState(Guid project, Guid mission, int expected, CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.DroneAiSources',N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync(ct)) return "NOT_CONNECTED";

        var states = await db.Database.SqlQuery<int>($"""
            SELECT CAST(COALESCE(w.State,0) AS int) AS [Value]
            FROM dbo.DroneMissionClips c
            JOIN dbo.DroneAiSources s ON s.ClipId=c.Id AND s.MissionId=c.MissionId
            LEFT JOIN dbo.AiVideoWorkItems w ON w.DatasetId=s.DatasetId AND w.ProjectId=s.ProjectId
                AND w.SourceVideoFileId=c.VideoFileId
            WHERE s.ProjectId={project} AND s.MissionId={mission} AND c.IsCurrent=1 AND c.State='PASSED'
            """).ToArrayAsync(ct);
        if (states.Any(s => s is 7 or 8)) return "FAILED";
        if (states.Any(s => s == 6)) return "RETRYING";
        if (states.Any(s => s != 5)) return "PROCESSING";
        return states.Length == expected && expected > 0 ? "COMPLETED" : "WAITING_FOR_CLIPS";
    }

    private static object SnapshotRoute(Inspections.CrewTaskRouteSnapshot route) => new
    {
        route.RouteId,
        route.GeometryVersion,
        route.Centerline,
        sections = route.DisplaySections().Select(section => new
        {
            section.SectionId,
            section.RoadSectionVersionId,
            section.FromM,
            section.ToM,
            section.WidthM,
            section.WarrantyEndsAt
        }).ToArray(),
        route.WarrantyEndsAt
    };

    internal async Task<bool> HasOpenMissionForRouteAsync(Guid project, Guid route, CancellationToken ct)
    {
        if (!await IsAvailableAsync(db, ct))
            return false;
        var active = await db.Database.SqlQuery<Mission>($"""
            SELECT * FROM dbo.DroneMissions WITH (HOLDLOCK)
            WHERE ProjectId={project} AND RouteId={route} AND State IN ('OFFERED','ACCEPTED')
            """).ToArrayAsync(ct);
        foreach (var mission in active)
        {
            if (mission.State == "OFFERED" || !(await Measure(mission, ct)).Complete)
                return true;
        }
        return false;
    }

    public Task<DroneMissionResult> CoverageAsync(DroneMissionActor actor, Guid project, Guid mission, CancellationToken ct)
        => Transaction(async token =>
        {
            var row = await AuthorizedMission(actor, project, mission, token);
            var data = await Measure(row, token);
            return new(200, new { missionId = row.Id, legs = data.Statuses(), missingIntervals = data.Missing(), data.Complete }, Version(row));
        }, ct);

    public Task<DroneMissionResult> ConfirmStripsAsync(DroneMissionActor actor, Guid project, Guid mission,
        ConfirmDroneStrips input, DroneMissionCommand command, CancellationToken ct)
        => Write(actor, project, mission, "STRIP_CONFIRMATIONS", input, command, async (locked, token) =>
        {
            var row = locked!;
            EnsureAccepted(row);
            ValidateIds(input.ReviewIds);
            var data = await Measure(row, token);
            var reviews = data.Reviews().Where(review => input.ReviewIds.Contains(review.ReviewId)).ToArray();
            if (reviews.Length != input.ReviewIds.Length) throw new DroneMissionException(409, "stale_clip");

            var now = clock.GetUtcNow();
            foreach (var review in reviews.OrderBy(review => review.ReviewId))
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.DroneStripConfirmations(Id,ClipId,SectionId,SegmentId,StripId,FromM,ToM,ActorId,ConfirmedAt)
                    VALUES({review.ReviewId},{review.ClipId},{review.SectionId},{review.SegmentId},{review.StripId},
                        {CoverageMeasure(review.FromM)},{CoverageMeasure(review.ToM)},{actor.Id},{now})
                    """, token);

            var saved = await Touch(row, token);
            var updated = await Measure(saved, token);
            return new(200, new { missionId = row.Id, confirmedReviewIds = input.ReviewIds, updated.Complete, version = Version(saved) }, Version(saved));
        }, ct);

    private static SqlParameter CoverageMeasure(decimal value) => new()
    {
        SqlDbType = SqlDbType.Decimal,
        Precision = 18,
        Scale = 3,
        Value = value
    };

    private static string GpsState(Clip clip) => clip.State switch
    {
        "PASSED" => "PASSED",
        "GPS_GAP" => "GPS_GAP",
        "SUPPLEMENT_REQUIRED" when clip.Reason != "VIDEO_METADATA_INVALID" => "SUPPLEMENT_REQUIRED",
        "SYSTEM_RETRY" or "SYSTEM_ERROR" => clip.State,
        _ => "PENDING"
    };

    private static string QualityState(Clip clip) => clip.Reason == "VIDEO_METADATA_INVALID" ? "SUPPLEMENT_REQUIRED"
        : clip.State is "PASSED" or "GPS_GAP" or "SUPPLEMENT_REQUIRED" ? "MEDIA_VALIDATED" : "PENDING";

    private async Task<MissionCoverage> Measure(Mission row, CancellationToken token)
    {
        var snapshot = ReadSnapshot(row);
        var requests = await db.Database.SqlQuery<Supplement>($"""
            SELECT LegId, CASE WHEN Action=N'REPLACE_TELEMETRY' THEN N'REPLACE_VIDEO' ELSE Action END AS Action,
                Reason,PreviousClipId FROM dbo.DroneSupplementRequests WHERE MissionId={row.Id} AND IsOpen=1
            """).ToArrayAsync(token);
        var clips = await db.Database.SqlQuery<Clip>($"""
            SELECT Id,LegId,VideoFileId,Generation,IsCurrent,State,Reason,Flown,VideoSha256
            FROM dbo.DroneMissionClips c WHERE c.MissionId={row.Id} AND (c.IsCurrent=1 OR EXISTS
                (SELECT 1 FROM dbo.DroneSupplementRequests s WHERE s.MissionId=c.MissionId AND s.IsOpen=1 AND s.PreviousClipId=c.Id))
            """).ToArrayAsync(token);
        var proof = await db.Database.SqlQuery<WidthConfirmation>($"""
            SELECT p.ClipId,p.SectionId,p.SegmentId,p.StripId,p.FromM,p.ToM
            FROM dbo.DroneStripConfirmations p JOIN dbo.DroneMissionClips c ON p.ClipId=c.Id
            WHERE c.MissionId={row.Id} AND c.IsCurrent=1 AND c.State=N'PASSED'
            """).ToArrayAsync(token);

        return Measure(snapshot, clips, requests, proof);
    }

    private static MissionCoverage Measure(Snapshot snapshot, Clip[] clips, Supplement[] requests, WidthConfirmation[] proof)
    {
        var cells = snapshot.Cells.ToLookup(cell => (cell.SectionId, cell.SegmentId, cell.StripId));
        var proofByClip = proof.ToLookup(confirm => confirm.ClipId);
        var evidence = clips.Where(clip => clip is { IsCurrent: true, State: "PASSED", Flown: not null })
            .Select(clip => new DroneClipEvidence(clip.LegId, clip.Id, JsonSerializer.Deserialize<DroneInterval[]>(clip.Flown!, Json) ?? [],
                proofByClip[clip.Id].SelectMany(confirm => cells[(confirm.SectionId, confirm.SegmentId, confirm.StripId)]
                    .Where(cell => cell.Range.FromM <= confirm.FromM && cell.Range.ToM >= confirm.ToM)
                    .Select(cell => new DroneWidthProof(cell, new(confirm.FromM, confirm.ToM)))).ToArray()))
            .ToArray();
        var coverage = DroneCoverage.Calculate(snapshot.Cells, snapshot.Legs.Select(leg => leg.Plan()).ToArray(), evidence);
        return new(snapshot, clips, requests, coverage);
    }

    private static void ValidateIds(Guid[]? ids)
    {
        if (ids is not { Length: > 0 and <= MaxRows } || ids.Contains(Guid.Empty) || ids.Length != ids.Distinct().Count())
            throw new DroneMissionException(422, "invalid_scope");
    }

    private static void EnsureAccepted(Mission row)
    {
        if (row.State != "ACCEPTED") throw new DroneMissionException(409, "invalid_state");
    }

    private async Task<Mission> Touch(Mission row, CancellationToken token)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissions SET State=State WHERE Id={row.Id}", token);
        return await RequiredMission(row.ProjectId, row.Id, token);
    }
}
