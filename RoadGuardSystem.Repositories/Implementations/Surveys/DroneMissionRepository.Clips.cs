using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Surveys;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class DroneMissionRepository
{
    private sealed record ClipSubmission(Guid LegId, AttachDroneClip Input);

    public Task<DroneMissionResult> AttachClipAsync(DroneMissionActor actor, Guid project, Guid mission, Guid leg,
        AttachDroneClip input, DroneMissionCommand command, CancellationToken ct)
        => Write(actor, project, mission, "M18", new ClipSubmission(leg, input), command, async (locked, token) =>
        {
            var row = locked!;
            EnsureAccepted(row);
            var data = await Measure(row, token);
            if (!string.Equals(data.Snapshot.Route.GeometryVersion, input.GeometryVersion, StringComparison.Ordinal))
                throw new DroneMissionException(409, "geometry_changed");
            if (!data.Snapshot.Legs.Any(item => item.LegId == leg))
                throw new DroneMissionException(404, "not_found");
            if (input.VideoFileId == Guid.Empty || input.TelemetryFileId is not null || input.ReplacesClipId == Guid.Empty)
                throw new DroneMissionException(422, "invalid_scope");

            var request = data.Requests.SingleOrDefault(item => item.LegId == leg);
            var previous = data.Clips.SingleOrDefault(clip => clip.LegId == leg);
            if (previous?.IsCurrent == true || input.ReplacesClipId != request?.PreviousClipId ||
                input.ReplacesClipId != previous?.Id ||
                (input.ReplacesClipId.HasValue && request?.Action != "REPLACE_VIDEO"))
                throw new DroneMissionException(409, "stale_clip");

            var video = await VerifiedVideo(row, input.VideoFileId, token);
            if (previous?.VideoSha256 == video)
                throw new DroneMissionException(409, "stale_clip");
            // Frames can be published between the PM request and the operator's replacement.
            if (previous is not null && await HasPublishedAiFrames(row.Id, previous.VideoFileId, token))
                throw new DroneMissionException(409, "source_conflict");

            if (await db.Database.SqlQuery<int>($"""
                SELECT 1 AS [Value] FROM dbo.DroneMissionClips
                WHERE MissionId={mission} AND LegId<>{leg} AND VideoSha256={video}
                """).AnyAsync(token))
                throw new DroneMissionException(409, "source_conflict");

            var clipId = Guid.NewGuid();
            var generation = (previous?.Generation ?? 0) + 1;
            var now = clock.GetUtcNow();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DroneMissionClips(Id,MissionId,LegId,VideoFileId,Generation,IsCurrent,State,VideoSha256,CreatedAt)
                VALUES({clipId},{mission},{leg},{input.VideoFileId},{generation},1,N'VALIDATING',{video},{now})
                """, token);
            if (request is not null)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE dbo.DroneSupplementRequests SET IsOpen=0 WHERE MissionId={mission} AND LegId={leg} AND IsOpen=1
                    """, token);
            // Count original slots ever submitted, including clips subsequently retired for replacement.
            // The mission lock serializes the final attachment with concurrent submissions and retries.
            var firstSubmittedAt = row.FirstSubmittedAt;
            if (firstSubmittedAt is null && row.DueAt.HasValue)
            {
                var submitted = data.Clips.Select(c => c.LegId).Append(leg).ToHashSet();
                if (data.Snapshot.Legs.Where(l => l.ParentLegId is null).All(l => submitted.Contains(l.LegId)))
                    firstSubmittedAt = now;
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DroneMissions SET FirstSubmittedAt=COALESCE(FirstSubmittedAt,{firstSubmittedAt})
                WHERE Id={mission}
                """, token);
            var saved = await RequiredMission(project, mission, token);
            return new(202, new { clipId, legId = leg, state = "VALIDATING", version = Version(saved) }, Version(saved));
        }, ct);

    private async Task<string> VerifiedVideo(Mission row, Guid fileId, CancellationToken token)
    {
        const string purpose = "SURVEY_VIDEO";
        const string mediaType = "video/mp4";
        var checksum = await (from file in db.Files
                              join scope in db.FileScopes on file.Id equals scope.FileId
                              join upload in db.UploadSessions on file.Id equals upload.FileId
                              where file.Id == fileId && scope.ProjectId == row.ProjectId && scope.TargetId == row.Id &&
                                  scope.OwnerUserId == row.OperatorId && scope.Purpose == purpose &&
                                  file.UploadedByUserId == row.OperatorId && file.MimeType == mediaType && file.SizeBytes > 0 &&
                                  file.SizeBytes <= UploadAdmissionPolicy.VideoMaxBytes && file.StorageUri == upload.ObjectKey &&
                                  upload.OwnerUserId == row.OperatorId && upload.SupersededByUploadId == null &&
                                  upload.Purpose == purpose && upload.MediaType == mediaType &&
                                  upload.Status == UploadSessionStatus.Verified && upload.ExpectedSizeBytes == file.SizeBytes &&
                                  upload.ExpectedChecksumSha256 == file.Checksum &&
                                  db.Database.SqlQuery<Guid>($"""
                                      SELECT FileId AS [Value] FROM dbo.DroneMissionUploadFiles WHERE MissionId={row.Id}
                                      """).Contains(file.Id)
                              select file.Checksum).SingleOrDefaultAsync(token);
        return checksum ?? throw new DroneMissionException(409, "file_not_ready");
    }

    public Task<DroneMissionResult> SupplementAsync(DroneMissionActor actor, Guid project, Guid mission,
        RequestDroneSupplement input, DroneMissionCommand command, CancellationToken ct)
        => Write(actor, project, mission, "W34", input, command, async (locked, token) =>
        {
            var row = locked!;
            EnsureAccepted(row);
            ValidateIds(input.LegIds);
            var reason = input.Reason?.Trim();
            if (reason is not { Length: > 0 and <= 1000 }) throw new DroneMissionException(422, "reason_required");

            var data = await Measure(row, token);
            var snapshot = data.Snapshot;
            var requested = snapshot.Legs.Where(leg => input.LegIds.Contains(leg.LegId)).OrderBy(leg => leg.LegId).ToArray();
            if (requested.Length != input.LegIds.Length) throw new DroneMissionException(422, "invalid_scope");

            var children = new List<Leg>();
            foreach (var leg in requested)
            {
                if (data.Requests.Any(request => request.LegId == leg.LegId))
                    throw new DroneMissionException(409, "source_conflict");

                var clip = data.Clips.SingleOrDefault(clip => clip.LegId == leg.LegId && clip.IsCurrent);
                if (clip is null)
                {
                    await AddRequest(row.Id, leg.LegId, "FIRST_UPLOAD", reason, actor.Id, null, token);
                    continue;
                }
                if (clip.State is "SYSTEM_RETRY" or "SYSTEM_ERROR" or "VALIDATING")
                    throw new DroneMissionException(409, "source_not_ready");

                if (clip.State == "PASSED")
                {
                    var gaps = Gaps(data, leg);
                    if (gaps.Count > 0)
                    {
                        var assigned = AssignedSupplementRanges(leg, snapshot.Legs, children);
                        var unassigned = gaps.SelectMany(gap => DroneCoverage.Subtract(gap, assigned)).ToArray();
                        if (unassigned.Length == 0) throw new DroneMissionException(409, "source_conflict");
                        foreach (var gap in unassigned)
                            children.Add(new(Guid.NewGuid(), gap.FromM, gap.ToM, leg.StripId, leg.LegId));
                        continue;
                    }
                    if (!data.Coverage.PendingWidth.Any(pending => pending.ClipId == clip.Id))
                        throw new DroneMissionException(409, "source_conflict");
                }

                // The current B4 reader has mission-level provenance and no revision fence.
                // Preserve every published frame by preventing replacement once this reader can see the source.
                if (await HasPublishedAiFrames(row.Id, clip.VideoFileId, token)) throw new DroneMissionException(409, "source_conflict");
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE dbo.DroneMissionClips SET IsCurrent=0,LeaseId=NULL,LeaseExpiresAt=NULL
                    WHERE Id={clip.Id} AND IsCurrent=1
                    """, token);
                await AddRequest(row.Id, leg.LegId, "REPLACE_VIDEO", reason, actor.Id, clip.Id, token);
            }
            if (snapshot.Legs.Length + children.Count > MaxRows) throw new DroneMissionException(422, "invalid_scope");
            if (children.Count > 0)
            {
                var next = JsonSerializer.Serialize(snapshot with { Legs = [.. snapshot.Legs, .. children] }, Json);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE dbo.DroneMissions SET Snapshot={next} WHERE Id={row.Id}
                    """, token);
                foreach (var child in children)
                    await AddRequest(row.Id, child.LegId, "PARTIAL_REFILM", reason, actor.Id, null, token);
            }
            var saved = await Touch(row, token);
            return new(200, new
            {
                missionId = row.Id,
                requestedLegIds = input.LegIds,
                supplementLegs = children,
                version = Version(saved)
            }, Version(saved));
        }, ct);

    private static IReadOnlyList<DroneInterval> AssignedSupplementRanges(Leg leg, Leg[] saved, List<Leg> added)
    {
        var byId = saved.ToDictionary(item => item.LegId);
        var lineage = new HashSet<Guid> { leg.LegId };
        var parent = leg.ParentLegId;
        while (parent is Guid id && lineage.Add(id))
            parent = byId[id].ParentLegId;

        // A failed child still owns its assigned interval. PM supplements that child directly.
        return DroneCoverage.Union(saved.Concat(added).Where(other => other.ParentLegId is not null &&
                other.StripId == leg.StripId && !lineage.Contains(other.LegId))
            .Select(other => new DroneInterval(other.FromM, other.ToM)));
    }

    private static IReadOnlyList<DroneInterval> Gaps(MissionCoverage data, Leg leg)
        => DroneCoverage.Union(data.Coverage.Cells.Where(cell => cell.Cell.StripId == leg.StripId).SelectMany(cell => cell.Missing)
            .Select(range => new DroneInterval(Math.Max(range.FromM, leg.FromM), Math.Min(range.ToM, leg.ToM))));

    private async Task AddRequest(Guid mission, Guid leg, string action, string reason, Guid actor, Guid? previous, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneSupplementRequests(Id,MissionId,LegId,Action,Reason,ActorId,PreviousClipId,RequestedAt,IsOpen)
            VALUES({id},{mission},{leg},{action},{reason},{actor},{previous},{now},1)
            """, token);
    }

    private async Task<bool> HasPublishedAiFrames(Guid mission, Guid video, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.AiMissionFrames',N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync(token))
            return false;
        // Legacy frames without a producer pin must conservatively protect the entire mission.
        if (await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.DroneAiSources',N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync(token))
            return await db.Database.SqlQuery<int>($"""
                SELECT 1 AS [Value] FROM dbo.AiMissionFrames f WITH(UPDLOCK,HOLDLOCK)
                LEFT JOIN dbo.AIDetections d ON d.Id=f.CandidateId
                LEFT JOIN dbo.AiVideoWorkItems w ON w.ProcessingJobId=d.ProcessingJobId AND w.ProjectId=f.ProjectId
                LEFT JOIN dbo.DroneAiSources s ON s.DatasetId=w.DatasetId AND s.MissionId=f.MissionId AND s.ProjectId=f.ProjectId
                WHERE f.MissionId={mission} AND (s.ClipId IS NULL OR w.SourceVideoFileId={video})
                """).AnyAsync(token);
        return await db.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM dbo.AiMissionFrames WITH(UPDLOCK,HOLDLOCK) WHERE MissionId={mission}
            """).AnyAsync(token);
    }
}
