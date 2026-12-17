using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Surveys;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class DroneMissionRepository
{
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
        if (search?.Length > 80 || state is not (null or "OFFERED" or "ACCEPTED" or "DECLINED") ||
            input.RouteId == Guid.Empty || input.OperatorId == Guid.Empty)
            throw new DroneMissionException(400, "bad_request");

        const string purpose = "operations.drone-missions.v1";
        var binding = new { project, search, state, input.RouteId, input.OperatorId };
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
        if (after is { } offset)
            rows = rows.Where(row => offset.Priority && !row.NeedsSupplement ||
                row.NeedsSupplement == offset.Priority && row.MissionId.CompareTo(offset.Id) > 0);

        var page = await rows.OrderByDescending(row => row.NeedsSupplement).ThenBy(row => row.MissionId)
            .Take(input.Limit + 1).ToArrayAsync(token);
        var codes = await DisplayCodes.MapAsync(db, "MISSION", page.Select(m => m.MissionId), token);
        var names = await DroneNames(page.Select(m => m.DroneId), token);
        var now = clock.GetUtcNow();
        var items = page.Take(input.Limit).Select(row => new DroneMissionOperationsItem(row.MissionId,
            row.ProjectId, row.RouteId, row.OperatorId, row.OperatorName, row.State, row.NeedsSupplement,
            Convert.ToBase64String(row.RowVersion), row.DroneId, names.GetValueOrDefault(row.DroneId.GetValueOrDefault()),
            row.AssignedAt, row.DueAt, row.AcceptedAt, row.FirstSubmittedAt,
            Late(row.State, row.DueAt, row.FirstSubmittedAt, now), codes.GetValueOrDefault(row.MissionId))).ToArray();
        var next = page.Length > input.Limit ? RoutingOperationsCursor.Encode(codec, actor.Id, purpose, binding,
            new(page[input.Limit - 1].MissionId, Priority: page[input.Limit - 1].NeedsSupplement)) : null;
        return new(200, new DroneMissionOperationsPage(items, next));
    }, ct);
}