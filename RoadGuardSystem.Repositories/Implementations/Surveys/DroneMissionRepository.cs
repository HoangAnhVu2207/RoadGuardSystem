using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Repositories.Surveys;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class DroneMissionRepository(RoadGuardDbContext db, TimeProvider clock) : IDroneMissionRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int MaxRows = 200;
    private const string MissionPositions = "MISSION_POSITIONS";

    private sealed record Leg(Guid LegId, decimal FromM, decimal ToM, string StripId, Guid? ParentLegId = null)
    {
        public DroneLegPlan Plan() => new(LegId, StripId, new(FromM, ToM));
    }

    private static object[] DisplayLegs(Guid mission, Leg[] legs, Dictionary<Guid, string> codes) =>
        legs.Select(leg => (object)new
        {
            leg.LegId,
            leg.FromM,
            leg.ToM,
            leg.StripId,
            leg.ParentLegId,
            legCode = codes.GetValueOrDefault(DisplayCodes.ChildKey(mission, leg.LegId))
        }).ToArray();

    private sealed record Snapshot(CrewTaskRouteSnapshot Route, Leg[] Legs, DroneRequiredCell[] Cells,
        MeasuredPoint[] MeasurePoints, int? ProjectionSrid, ProjectionLimits? ProjectionLimits,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PlanMode = null);
    private sealed record MeasuredPoint(decimal MeasureM, decimal Longitude, decimal Latitude);
    private sealed record ProjectionLimits(double MaxCrossTrackM, double MaxSampleDistanceM, double MaxMeasureStepM, double BranchAmbiguityM);
    private sealed record Mission(Guid Id, Guid ProjectId, Guid RouteId, Guid OperatorId, Guid? DroneId, string State,
        string? DeclineReason, string Snapshot, byte[] RowVersion,
        DateTimeOffset? AssignedAt, DateTimeOffset? DueAt, DateTimeOffset? AcceptedAt, DateTimeOffset? FirstSubmittedAt);

    private sealed record Receipt(string RequestHash, string Response, string Version);
    private sealed record DroneItem(Guid DroneId, string DisplayName);

    public Task<DroneMissionResult> OfferAsync(DroneMissionActor actor, Guid project, OfferDroneMission input,
        DroneMissionCommand command, CancellationToken ct) => Write(actor, project, Guid.Empty, "W32", input, command,
        async (_, token) =>
        {
            if (input.DueAt == default) throw new DroneMissionException(422, "invalid_due_at");
            if (input.RouteId == Guid.Empty || input.OperatorId == Guid.Empty || string.IsNullOrWhiteSpace(input.GeometryVersion) ||
                input.GeometryVersion.Length > 128 || input.PlanMode is not (null or MissionPositions) ||
                input.Legs is not { Length: > 0 and <= MaxRows } ||
                input.VerificationTargets is not { Length: <= MaxRows } ||
                input.Legs.Any(l => l is null || !ValidRange(l.FromM, l.ToM) || string.IsNullOrWhiteSpace(l.StripId) || l.StripId.Length > 64) ||
                input.VerificationTargets.Any(v => v is null || v.PointId == Guid.Empty || v.CaseId == Guid.Empty || v.ReportId == Guid.Empty) ||
                input.VerificationTargets.Select(v => v.PointId).Distinct().Count() != input.VerificationTargets.Length)
                throw new DroneMissionException(422, "invalid_scope");

            var route = await CrewTaskRouteResolver.ReadAsync(db, project, input.RouteId, token)
                ?? throw new DroneMissionException(404, "not_found");
            if (!route.SourceCurrent || !string.Equals(route.GeometryVersion, input.GeometryVersion, StringComparison.Ordinal))
                throw new DroneMissionException(409, "geometry_changed");
            if (!await CrewTaskRouteResolver.EligibleAssignees(db, project, UserRoleCode.DroneOperator, clock.GetUtcNow())
                    .AnyAsync(op => op.Id == input.OperatorId, token))
                throw new DroneMissionException(422, "operator_not_eligible");

            var legs = input.Legs.Select(l => new Leg(l.LegId, l.FromM, l.ToM, l.StripId)).OrderBy(l => l.FromM).ThenBy(l => l.LegId).ToArray();
            var sections = route.Sections.Select(s => new DronePlanSection(s.SectionId, s.RoadSectionVersionId,
                new((decimal)s.FromM, (decimal)s.ToM))).ToArray();
            if (input.PlanMode == MissionPositions)
                ValidatePositionLegs(legs, sections[^1].Range.ToM);

            var srid = await db.Projects.Where(p => p.Id == project).Select(p => p.EngineeringUtmSrid).SingleAsync(token);
            var (points, limits, strips) = input.PlanMode == MissionPositions
                ? await MissionPositionProjection(route, legs, srid, token)
                : await LegacyProjection(project, route, token);
            var cells = await Cells(route, strips, token);
            if (!DroneMissionPlan.ValidatePlan(sections, cells, legs.Select(l => l.Plan()).ToArray()).IsValid)
                throw new DroneMissionException(422, "invalid_scope");

            // The worker deserializes the measure step as a positive decimal.
            if (srid is not int projectionSrid || limits is null ||
                limits.MaxMeasureStepM is < 1e-28 or >= (double)decimal.MaxValue ||
                !HasRouteProjection(points, projectionSrid, sections[^1].Range.ToM))
                throw new DroneMissionException(422, "route_projection_unavailable");

            var id = Guid.NewGuid();
            var snapshot = new Snapshot(route, legs, cells, points, srid, limits, input.PlanMode);
            var json = JsonSerializer.Serialize(snapshot, Json);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DroneMissions(Id,ProjectId,RouteId,OperatorId,State,Snapshot,AssignedAt,DueAt)
                VALUES({id},{project},{route.RouteId},{input.OperatorId},N'OFFERED',{json},{clock.GetUtcNow()},{input.DueAt.ToUniversalTime()})
                """, token);
            foreach (var target in input.VerificationTargets.OrderBy(t => t.PointId))
                await BindPoint(project, id, target, route, token);
            var row = await RequiredMission(project, id, token);
            return new(201, Basic(row, snapshot, null, await DisplayCodes.GetAsync(db, "MISSION", row.Id, token)), Version(row));
        }, ct);

    public Task<DroneMissionResult> RespondAsync(DroneMissionActor actor, Guid project, Guid mission,
        RespondToDroneMission input, DroneMissionCommand command, CancellationToken ct)
        => Write(actor, project, mission, "M17", input, command, async (locked, token) =>
        {
            var row = locked!;
            if (row.State != "OFFERED") throw new DroneMissionException(409, "invalid_state");
            var reason = input.Reason?.Trim();
            string next;
            switch (input.Decision)
            {
                case "ACCEPT" when input.DroneId is Guid id && id != Guid.Empty && input.Reason is null:
                    if (!await db.DroneDevices.FromSqlInterpolated($"SELECT * FROM dbo.DroneDevices WITH (HOLDLOCK) WHERE Id={id}")
                            .AnyAsync(d => d.Status == DroneDeviceStatus.Active, token))
                        throw new DroneMissionException(422, "drone_not_eligible");
                    next = "ACCEPTED";
                    break;
                case "DECLINE" when input.DroneId is null && reason is { Length: > 0 and <= 1000 }:
                    next = "DECLINED";
                    break;
                default:
                    throw new DroneMissionException(422, "invalid_response");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DroneMissions SET State={next},DroneId={input.DroneId},DeclineReason={reason},
                    AcceptedAt={(next == "ACCEPTED" ? clock.GetUtcNow() : (DateTimeOffset?)null)} WHERE Id={mission}
                """, token);
            if (next == "DECLINED")
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionTargets SET IsCurrent=0 WHERE MissionId={mission}", token);
            var saved = await RequiredMission(project, mission, token);
            return new(200, Basic(saved, ReadSnapshot(saved), await DroneName(saved, token), await DisplayCodes.GetAsync(db, "MISSION", saved.Id, token)), Version(saved));
        }, ct);

    public Task<DroneMissionResult> ListAsync(DroneMissionActor actor, Guid? project, Guid? after, int limit, CancellationToken ct, string? search = null)
        => Transaction(async token =>
        {
            if (project is Guid id) await GuardProject(actor, id, token);
            else await GuardActor(actor, token);
            var today = VietnamBusinessDate.From(clock.GetUtcNow());
            var missions = project is Guid projectId
                ? db.Database.SqlQuery<Mission>($"SELECT * FROM dbo.DroneMissions WHERE ProjectId={projectId}")
                : db.Database.SqlQuery<Mission>($"""
                    SELECT m.* FROM dbo.DroneMissions m
                    WHERE m.OperatorId={actor.Id} AND EXISTS
                    (SELECT 1 FROM dbo.ProjectMembers p WHERE p.UserId={actor.Id} AND p.ProjectId=m.ProjectId
                     AND p.RoleCode={actor.Role.ToDbCode()} AND p.Status={(byte)ProjectMemberStatus.Active}
                     AND p.ValidFrom<={today} AND (p.ValidTo IS NULL OR p.ValidTo>={today}))
                    """);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var code = search.Trim().ToUpperInvariant();
                if (Guid.TryParse(code, out var key)) missions = missions.Where(m => m.Id == key);
                else if (DisplayCodes.IsValid(code) && await DisplayCodes.InstalledAsync(db, token))
                {
                    var matches = DisplayCodes.Query(db, "MISSION").Where(c => c.Code == code);
                    missions = missions.Where(m => matches.Any(c => c.ObjectId == m.Id));
                }
                else missions = missions.Where(m => false);
            }
            if (after is Guid cursor) missions = missions.Where(m => m.Id.CompareTo(cursor) > 0);
            var rows = await missions.OrderBy(m => m.Id).Take(limit + 1).ToArrayAsync(token);
            var codes = await DisplayCodes.MapAsync(db, "MISSION", rows.Select(m => m.Id), token);
            var snapshots = rows.Take(limit).ToDictionary(row => row.Id, ReadSnapshot);
            var routes = await DisplayCodes.MapAsync(db, "ROUTE",
                rows.Select(row => DisplayCodes.ChildKey(row.ProjectId, row.RouteId)), token);
            var legs = await DisplayCodes.MapAsync(db, "LEG", snapshots.SelectMany(pair =>
                pair.Value.Legs.Select(leg => DisplayCodes.ChildKey(pair.Key, leg.LegId))), token);
            var names = await DroneNames(rows.Select(m => m.DroneId), token);
            var now = clock.GetUtcNow();
            return Page(rows, limit, row => row.Id, row =>
            {
                var snapshot = snapshots[row.Id];
                return new
                {
                    missionId = row.Id,
                    missionCode = codes.GetValueOrDefault(row.Id),
                    row.ProjectId,
                    row.RouteId,
                    routeCode = routes.GetValueOrDefault(DisplayCodes.ChildKey(row.ProjectId, row.RouteId)),
                    row.State,
                    row.OperatorId,
                    row.DeclineReason,
                    row.DroneId,
                    droneName = names.GetValueOrDefault(row.DroneId.GetValueOrDefault()),
                    row.AssignedAt,
                    row.DueAt,
                    row.AcceptedAt,
                    row.FirstSubmittedAt,
                    isLate = Late(row.State, row.DueAt, row.FirstSubmittedAt, now),
                    legs = DisplayLegs(row.Id, snapshot.Legs, legs),
                    snapshot.PlanMode,
                    version = Version(row)
                };
            });
        }, ct);

    public Task<DroneMissionResult> DronesAsync(DroneMissionActor actor, Guid project, Guid mission, Guid? after, int limit,
        CancellationToken ct) => Transaction(async token =>
    {
        var row = await AuthorizedMission(actor, project, mission, token);
        var query = db.DroneDevices.AsNoTracking().Where(d => d.Status == DroneDeviceStatus.Active && row.State == "OFFERED");
        if (after is Guid cursor) query = query.Where(d => d.Id.CompareTo(cursor) > 0);
        var result = await query.OrderBy(d => d.Id).Select(d => new { d.Id, d.Model, d.SerialNo }).Take(limit + 1).ToArrayAsync(token);
        return Page(result, limit, d => d.Id, d => new DroneItem(d.Id, Label(d.Id, d.Model, d.SerialNo)));
    }, ct);

    private static string Label(Guid id, string? model, string serial)
    {
        var suffix = serial.Length > 6 ? serial[^6..] : serial;
        return $"{model ?? "Drone"} · {suffix} · {id.ToString("N")[..8]}";
    }

    internal async Task<Dictionary<Guid, string>> DroneNames(IEnumerable<Guid?> requested, CancellationToken token)
    {
        var ids = requested.OfType<Guid>().Distinct().ToArray();
        if (ids.Length == 0) return [];
        // A retired device still identifies an accepted mission.
        var devices = await db.DroneDevices.AsNoTracking().Where(d => ids.Contains(d.Id))
            .Select(d => new { d.Id, d.Model, d.SerialNo }).ToArrayAsync(token);
        return devices.ToDictionary(d => d.Id, d => Label(d.Id, d.Model, d.SerialNo));
    }

    private async Task<string?> DroneName(Mission row, CancellationToken token) =>
        row.DroneId is Guid id ? (await DroneNames([id], token)).GetValueOrDefault(id) : null;

    private static bool? Late(string state, DateTimeOffset? due, DateTimeOffset? submitted, DateTimeOffset now) =>
        due is null || state == "DECLINED" ? null : (submitted ?? now) > due.Value;

    private Task<DroneMissionResult> Write<T>(DroneMissionActor actor, Guid project, Guid mission, string operation, T input,
        DroneMissionCommand command, Func<Mission?, CancellationToken, Task<DroneMissionResult>> change, CancellationToken ct)
        => Transaction(async token =>
        {
            Mission? row = null;
            if (mission != Guid.Empty) row = await AuthorizedMission(actor, project, mission, token);
            else
            {
                await GeometryWorkflowPersistenceService.LockProjectAsync(db, project, token);
                await GuardProject(actor, project, token);
            }
            var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input, Json)));
            var receipt = await db.Database.SqlQuery<Receipt>($"""
                SELECT RequestHash,Response,Version FROM dbo.DroneMissionReceipts WITH(UPDLOCK,HOLDLOCK)
                WHERE ActorId={actor.Id} AND ProjectId={project} AND Operation={operation} AND ResourceId={mission}
                AND RequestKey={command.Key}
                """).SingleOrDefaultAsync(token);
            if (receipt is not null)
            {
                if (receipt.RequestHash != hash) throw new DroneMissionException(409, "idempotency_conflict");
                return new(operation == "W32" ? 201 : operation == "M18" ? 202 : 200,
                    JsonSerializer.Deserialize<JsonElement>(receipt.Response, Json), receipt.Version);
            }
            if (row is not null && command.Version != Version(row)) throw new DroneMissionException(412, "stale_version");
            var result = await change(row, token);
            var payload = JsonSerializer.Serialize(result.Payload, Json);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DroneMissionReceipts(ActorId,ProjectId,Operation,ResourceId,RequestKey,RequestHash,Response,Version)
                VALUES({actor.Id},{project},{operation},{mission},{command.Key},{hash},{payload},{result.Version})
                """, token);
            return result;
        }, ct);

    private Task<DroneMissionResult> Transaction(Func<CancellationToken, Task<DroneMissionResult>> action, CancellationToken ct)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!await IsAvailableAsync(db, ct)) throw new DroneMissionException(503, "service_unavailable");
            var result = await action(ct);
            await transaction.CommitAsync(ct);
            return result;
        });

    private async Task<Mission> AuthorizedMission(DroneMissionActor actor, Guid project, Guid mission, CancellationToken ct)
    {
        await GuardProject(actor, project, ct);
        var row = await RequiredMission(project, mission, ct);
        if (actor.Role == UserRoleCode.DroneOperator && row.OperatorId != actor.Id)
            throw new DroneMissionException(404, "not_found");
        return row;
    }

    private async Task GuardProject(DroneMissionActor actor, Guid project, CancellationToken ct)
    {
        if (!await CrewTaskRouteResolver.EligibleAssignees(db, project, actor.Role, clock.GetUtcNow()).AnyAsync(p => p.Id == actor.Id, ct))
            throw new DroneMissionException(403, "access_forbidden");
    }

    private async Task GuardActor(DroneMissionActor actor, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == actor.Id && u.RoleCode == actor.Role && u.Status == UserStatus.Active
                && !u.MustChangePassword && db.Roles.Any(r => r.Code == actor.Role && r.IsActive), ct))
            throw new DroneMissionException(403, "access_forbidden");
    }

    private async Task<Mission> RequiredMission(Guid project, Guid mission, CancellationToken ct)
        => await db.Database.SqlQuery<Mission>($"SELECT * FROM dbo.DroneMissions WITH(UPDLOCK,HOLDLOCK) WHERE ProjectId={project} AND Id={mission}")
            .SingleOrDefaultAsync(ct) ?? throw new DroneMissionException(404, "not_found");

    private async Task BindPoint(Guid project, Guid mission, MissionVerificationTarget target, CrewTaskRouteSnapshot route, CancellationToken ct)
    {
        if (!await ReporterVerificationPoint.IsAvailableAsync(db, ct)) throw new DroneMissionException(503, "service_unavailable");
        var routeSections = route.Sections.Select(s => s.RoadSectionVersionId).ToArray();
        var valid = await (from p in db.Set<ReporterVerificationPoint>()
                           join report in db.Set<HuyCaseReportLink>() on new { p.CaseId, p.ReportId } equals new { report.CaseId, report.ReportId }
                           join incident in db.IncidentCases on p.CaseId equals incident.Id
                           where p.Id == target.PointId && p.ProjectId == project && p.CaseId == target.CaseId && p.ReportId == target.ReportId
                               && report.EndedAt == null && incident.ProjectId == project && routeSections.Contains(p.RoadSectionVersionId)
                               && (incident.Status == IncidentCaseStatus.Open || incident.Status == IncidentCaseStatus.AwaitingEvidence)
                           select p.Id).AnyAsync(ct);
        if (!valid) throw new DroneMissionException(422, "invalid_scope");
        if (await db.Database.SqlQuery<int>($"""
                SELECT 1 AS [Value] FROM dbo.DroneMissionTargets WITH(UPDLOCK,HOLDLOCK)
                WHERE ProjectId={project} AND PointId={target.PointId} AND IsCurrent=1
                """).AnyAsync(ct))
            throw new DroneMissionException(409, "source_conflict");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneMissionTargets(MissionId,ProjectId,CaseId,ReportId,PointId)
            VALUES({mission},{project},{target.CaseId},{target.ReportId},{target.PointId})
            """, ct);
    }

    private static async Task<bool> IsAvailableAsync(RoadGuardDbContext db, CancellationToken ct)
        => await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.DroneMissions',N'U') IS NOT NULL
                AND COL_LENGTH(N'dbo.DroneMissions', N'AssignedAt') IS NOT NULL
                AND COL_LENGTH(N'dbo.DroneMissions', N'DueAt') IS NOT NULL
                AND COL_LENGTH(N'dbo.DroneMissions', N'AcceptedAt') IS NOT NULL
                AND COL_LENGTH(N'dbo.DroneMissions', N'FirstSubmittedAt') IS NOT NULL
                AND OBJECT_ID(N'dbo.DroneRouteMeasurePoints',N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.DroneRouteProjectionProfiles',N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.DroneMissionTargets',N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.DroneMissionReceipts',N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.DroneMissionClips',N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.DroneMissionUploadFiles',N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.DroneStripConfirmations',N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.DroneSupplementRequests',N'U') IS NOT NULL
                THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct) == 1;

    public static async Task<DroneRouteStrip[]> ReadStripsAsync(RoadGuardDbContext db, Guid project, Guid route, string version, CancellationToken ct)
        => await db.Database.SqlQueryRaw<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.DroneRouteStrips',N'U') IS NULL THEN 0 ELSE 1 END AS [Value]")
            .SingleAsync(ct) == 0 ? [] : await db.Database.SqlQuery<DroneRouteStrip>($"""
                SELECT SectionId,StripId,FromM,ToM,ReverseSection FROM dbo.DroneRouteStrips
                WHERE ProjectId={project} AND RouteId={route} AND GeometryVersion={version}
                """).OrderBy(s => s.FromM).ThenBy(s => s.StripId).ToArrayAsync(ct);

    private static Snapshot ReadSnapshot(Mission row) => JsonSerializer.Deserialize<Snapshot>(row.Snapshot, Json)
        ?? throw new DroneMissionException(503, "service_unavailable");
    private static string Version(Mission row) => Convert.ToBase64String(row.RowVersion);
    private static bool ValidRange(decimal from, decimal to) => from >= 0 && to > from &&
        to <= 999_999_999_999_999m && decimal.Round(from, 3) == from && decimal.Round(to, 3) == to;
    private sealed record MissionSummary(Guid MissionId, Guid RouteId, Leg[] Legs, string State, string Version,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PlanMode,
        Guid? DroneId, string? DroneName,
        DateTimeOffset? AssignedAt, DateTimeOffset? DueAt, DateTimeOffset? AcceptedAt, DateTimeOffset? FirstSubmittedAt, bool? IsLate, string? MissionCode);
    private MissionSummary Basic(Mission row, Snapshot snapshot, string? name, string? code) =>
        new(row.Id, row.RouteId, snapshot.Legs, row.State, Version(row), snapshot.PlanMode,
            row.DroneId, name, row.AssignedAt, row.DueAt, row.AcceptedAt, row.FirstSubmittedAt,
            Late(row.State, row.DueAt, row.FirstSubmittedAt, clock.GetUtcNow()), code);
    private static DroneMissionResult Page<T, TItem>(T[] rows, int limit, Func<T, Guid> id, Func<T, TItem> select) =>
        new(200, new { items = rows.Take(limit).Select(select).ToArray(), nextCursor = rows.Length > limit ? id(rows[limit - 1]).ToString("D") : null });
}
