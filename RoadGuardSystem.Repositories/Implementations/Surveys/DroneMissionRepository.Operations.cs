using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Surveys;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class DroneMissionRepository
{
    private sealed record MissionAi(Guid MissionId, string AiState);
    private sealed record SupplementRow(Guid MissionId, Guid LegId, string State);
    private sealed record MissionOperationsRow(Guid MissionId, Guid ProjectId, Guid RouteId, Guid OperatorId,
        string? OperatorName, string State, bool NeedsSupplement, byte[] RowVersion, Guid? DroneId,
        DateTimeOffset? AssignedAt, DateTimeOffset? DueAt, DateTimeOffset? AcceptedAt, DateTimeOffset? FirstSubmittedAt);

    public Task<DroneMissionResult> SearchAsync(DroneMissionActor actor, Guid project, DroneMissionOperationsQuery input,
        IRoutingCursorCodec codec, CancellationToken ct) => Transaction(async token =>
    {
        await GuardProject(actor, project, token);
        var search = input.Search?.Trim().ToLowerInvariant().Replace('đ', 'd');
        if (string.IsNullOrEmpty(search)) search = null;
        var state = input.State?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(state)) state = null;
        if (input.Sort is not (null or "codeAsc" or "codeDesc" or "dueAtAsc" or "dueAtDesc") ||
            input.AiState is not (null or "NOT_CONNECTED" or "FAILED" or "RETRYING" or "PROCESSING" or "COMPLETED" or "WAITING_FOR_CLIPS") ||
            search?.Length > 80 || state is not (null or "OFFERED" or "ACCEPTED" or "DECLINED") ||
            input.RouteId == Guid.Empty || input.OperatorId == Guid.Empty)
            throw new DroneMissionException(400, "bad_request");

        const string purpose = "operations.drone-missions.v1";
        var binding = new { project, search, state, input.RouteId, input.OperatorId, input.Sort, input.NeedsSupplement, input.AiState };
        if (!RoutingOperationsCursor.TryDecode(codec, input.Cursor, actor.Id, purpose, binding, out var after))
            throw new DroneMissionException(400, "invalid_cursor");

        var rows = db.Database.SqlQuery<MissionOperationsRow>($"""
            SELECT m.Id AS MissionId,m.ProjectId,m.RouteId,m.OperatorId,u.DisplayName AS OperatorName,m.State,m.RowVersion,
              m.DroneId,m.AssignedAt,m.DueAt,m.AcceptedAt,m.FirstSubmittedAt,
              CAST(CASE WHEN m.State=N'ACCEPTED' AND
                (EXISTS (SELECT 1 FROM dbo.DroneSupplementRequests s WHERE s.MissionId=m.Id AND s.IsOpen=1) OR
                 EXISTS (SELECT 1 FROM dbo.DroneMissionClips c WHERE c.MissionId=m.Id AND c.IsCurrent=1
                    AND c.State IN (N'GPS_GAP',N'SUPPLEMENT_REQUIRED'))) THEN 1 ELSE 0 END AS bit) AS NeedsSupplement
            FROM dbo.DroneMissions m LEFT JOIN dbo.Users u ON u.Id=m.OperatorId
            WHERE m.ProjectId={project}
            """);
        if (input.RouteId is { } routeId) rows = rows.Where(row => row.RouteId == routeId);
        if (input.OperatorId is { } operatorId) rows = rows.Where(row => row.OperatorId == operatorId);
        if (state is not null) rows = rows.Where(row => row.State == state);
        if (Guid.TryParseExact(search, "D", out var id) || Guid.TryParseExact(search, "N", out id))
        {
            rows = rows.Where(row => row.MissionId == id || row.OperatorId == id);
        }
        else if (search is not null)
        {
            var key = search.Replace("-", "");
            var matched = await DisplayCodes.FindAsync(db, "MISSION", project, input.Search, token);
            rows = rows.Where(row => row.MissionId == matched ||
                key != "" && (EF.Functions.Collate(row.MissionId.ToString().Replace("-", ""), "Latin1_General_100_CI_AS").Contains(key) ||
                    EF.Functions.Collate(row.OperatorId.ToString().Replace("-", ""), "Latin1_General_100_CI_AS").Contains(key)) ||
                row.OperatorName != null &&
                    EF.Functions.Collate(EF.Functions.Collate(row.OperatorName, "Latin1_General_100_BIN2").Replace("Đ", "D").Replace("đ", "d"),
                        "Latin1_General_100_CI_AI").Contains(search));
        }
        if (input.NeedsSupplement is bool requested)
            rows = rows.Where(row => row.NeedsSupplement == requested);

        var connected = await db.Database.SqlQueryRaw<bool>("SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.DroneAiSources',N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync(token);
        // Match W33's precedence, counting only current, passed clip sources.
        var ai = connected ? db.Database.SqlQuery<MissionAi>($"""
            SELECT m.Id MissionId,
              CASE WHEN a.Priority=4 THEN 'FAILED' WHEN a.Priority=3 THEN 'RETRYING'
                   WHEN a.Priority=2 THEN 'PROCESSING'
                   WHEN a.Total>0 AND a.Total=(SELECT COUNT(*) FROM OPENJSON(m.Snapshot,'$.legs')) THEN 'COMPLETED'
                   ELSE 'WAITING_FOR_CLIPS' END AiState
            FROM dbo.DroneMissions m
            CROSS APPLY (
              SELECT COUNT(*) Total, MAX(CASE WHEN w.State IN (7,8) THEN 4 WHEN w.State=6 THEN 3
                   WHEN w.State=5 THEN 1 ELSE 2 END) Priority
              FROM dbo.DroneMissionClips c JOIN dbo.DroneAiSources s ON s.ClipId=c.Id AND s.MissionId=c.MissionId
              LEFT JOIN dbo.AiVideoWorkItems w ON w.DatasetId=s.DatasetId AND w.ProjectId=s.ProjectId AND w.SourceVideoFileId=c.VideoFileId
              WHERE s.ProjectId=m.ProjectId AND s.MissionId=m.Id AND c.IsCurrent=1 AND c.State='PASSED'
            ) a WHERE m.ProjectId={project}
            """) : null;
        if (input.AiState is string wanted)
        {
            if (ai != null) rows = rows.Where(row => ai.Any(a => a.MissionId == row.MissionId && a.AiState == wanted));
            else if (wanted != "NOT_CONNECTED") rows = rows.Where(row => false);
        }
        if (input.Sort is "codeAsc" or "codeDesc" && await DisplayCodes.InstalledAsync(db, token))
        {
            var catalog = DisplayCodes.Query(db, "MISSION").Where(c => c.ProjectId == project);
            var keyed = rows.Select(row => new { Row = row, Code = catalog.Where(c => c.ObjectId == row.MissionId).Select(c => c.Code).FirstOrDefault() });
            var descending = input.Sort == "codeDesc";
            if (after != null)
            {
                var previous = await keyed.SingleOrDefaultAsync(x => x.Row.MissionId == after.Id, token)
                    ?? throw new DroneMissionException(400, "invalid_cursor");
                var key = previous.Code;
                keyed = keyed.Where(x => key != null && (x.Code == null || (descending ? x.Code!.CompareTo(key) < 0 : x.Code!.CompareTo(key) > 0))
                    || x.Code == key && x.Row.MissionId.CompareTo(after.Id) > 0);
            }
            var ordered = keyed.OrderBy(x => x.Code == null);
            rows = (descending ? ordered.ThenByDescending(x => x.Code) : ordered.ThenBy(x => x.Code))
                .ThenBy(x => x.Row.MissionId).Select(x => x.Row);
        }
        else if (input.Sort is "dueAtAsc" or "dueAtDesc")
        {
            var descending = input.Sort == "dueAtDesc";
            if (after != null)
                rows = rows.Where(x => after.At != null && (x.DueAt == null || (descending ? x.DueAt < after.At : x.DueAt > after.At))
                    || x.DueAt == after.At && x.MissionId.CompareTo(after.Id) > 0);
            var ordered = rows.OrderBy(x => x.DueAt == null);
            rows = (descending ? ordered.ThenByDescending(x => x.DueAt) : ordered.ThenBy(x => x.DueAt)).ThenBy(x => x.MissionId);
        }
        else if (input.Sort != null)
        {
            if (after != null) rows = rows.Where(x => x.MissionId.CompareTo(after.Id) > 0);
            rows = rows.OrderBy(x => x.MissionId);
        }
        else
        {
            if (after is { } offset)
                rows = rows.Where(row => offset.Priority && !row.NeedsSupplement ||
                    row.NeedsSupplement == offset.Priority && row.MissionId.CompareTo(offset.Id) > 0);

            rows = rows.OrderByDescending(row => row.NeedsSupplement).ThenBy(row => row.MissionId);
        }
        var page = await rows.Take(input.Limit + 1).ToArrayAsync(token);
        var ids = page.Select(row => row.MissionId).ToArray();
        var states = ai == null ? new Dictionary<Guid, string>() :
            await ai.Where(a => ids.Contains(a.MissionId)).ToDictionaryAsync(a => a.MissionId, a => a.AiState, token);
        var supplements = (await db.Database.SqlQuery<SupplementRow>($"""
            SELECT s.MissionId,s.LegId,'SUPPLEMENT_REQUIRED' State FROM dbo.DroneSupplementRequests s WHERE s.IsOpen=1
            UNION ALL
            SELECT c.MissionId,c.LegId,c.State FROM dbo.DroneMissionClips c WHERE c.IsCurrent=1 AND c.State IN ('GPS_GAP','SUPPLEMENT_REQUIRED')
            """).Where(s => ids.Contains(s.MissionId)).ToArrayAsync(token)).ToLookup(s => s.MissionId);
        var codes = await DisplayCodes.MapAsync(db, "MISSION", page.Select(m => m.MissionId), token);
        var routes = await DisplayCodes.MapAsync(db, "ROUTE",
            page.Select(row => DisplayCodes.ChildKey(project, row.RouteId)), token);
        var names = await DroneNames(page.Select(m => m.DroneId), token);
        var now = clock.GetUtcNow();
        var items = page.Take(input.Limit).Select(row => new DroneMissionOperationsItem(row.MissionId,
            row.ProjectId, row.RouteId, row.OperatorId, row.OperatorName, row.State, row.NeedsSupplement,
            Convert.ToBase64String(row.RowVersion), row.DroneId, names.GetValueOrDefault(row.DroneId.GetValueOrDefault()),
            row.AssignedAt, row.DueAt, row.AcceptedAt, row.FirstSubmittedAt,
            Late(row.State, row.DueAt, row.FirstSubmittedAt, now), codes.GetValueOrDefault(row.MissionId),
            states.GetValueOrDefault(row.MissionId, "NOT_CONNECTED"),
            row.NeedsSupplement ? supplements[row.MissionId].OrderBy(s => s.LegId).ThenByDescending(s => s.State == "SUPPLEMENT_REQUIRED")
                .DistinctBy(s => s.LegId).Select(s => new DroneSupplementLeg(s.LegId, s.State)).ToArray() : [],
            routes.GetValueOrDefault(DisplayCodes.ChildKey(project, row.RouteId)))).ToArray();
        var next = page.Length > input.Limit ? RoutingOperationsCursor.Encode(codec, actor.Id, purpose, binding,
            new(page[input.Limit - 1].MissionId, page[input.Limit - 1].DueAt, Priority: page[input.Limit - 1].NeedsSupplement)) : null;
        return new(200, new DroneMissionOperationsPage(items, next));
    }, ct);
}