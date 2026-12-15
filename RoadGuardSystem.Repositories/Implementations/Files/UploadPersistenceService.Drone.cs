using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Files;

public sealed partial class UploadPersistenceService
{
    private const string DroneMissionsTable = "dbo.DroneMissions";
    private const string DroneMissionUploadFilesTable = "dbo.DroneMissionUploadFiles";
    private const string DroneMissionClipsTable = "dbo.DroneMissionClips";

    public async Task<DroneUploadAccess> GetDroneUploadTargetAccessAsync(Guid actor, UserRoleCode role, Guid project,
        Guid target, string purpose, CancellationToken token)
    {
        if (!await HasDroneUploadTableAsync(DroneMissionsTable, token)) return DroneUploadAccess.Legacy;
        var mission = await ReadDroneUploadMissionAsync(target, lockMission: false, token);
        if (mission is null) return DroneUploadAccess.Legacy;
        if (role != UserRoleCode.DroneOperator || !SurveyPurpose(purpose) ||
            !await CanUploadToDroneMissionAsync(mission, project, actor, token) ||
            !await HasDroneUploadTableAsync(DroneMissionUploadFilesTable, token))
            return DroneUploadAccess.Denied;
        return DroneUploadAccess.Allowed;
    }

    public async Task<DroneUploadAccess> GetDroneUploadFileAccessAsync(Guid actor, UserRoleCode role, Guid fileId,
        bool uploadSession, CancellationToken token)
    {
        var missionId = await ReadDroneUploadBindingAsync(fileId, token);
        if (missionId is null) return DroneUploadAccess.Legacy;
        if (role != UserRoleCode.DroneOperator && (role != UserRoleCode.ProjectManager || uploadSession))
            return DroneUploadAccess.Denied;

        async Task<DroneUploadAccess> Read(CancellationToken ct)
        {
            var scope = await _context.FileScopes.AsNoTracking().SingleOrDefaultAsync(row => row.FileId == fileId, ct);
            if (scope?.ProjectId is not Guid project || scope.TargetId != missionId || !SurveyPurpose(scope.Purpose))
                return DroneUploadAccess.Denied;
            await MultipartReceiptAuthority.LockAsync(_context, actor, project, ct);
            var mission = await ReadDroneUploadMissionAsync(missionId.Value, lockMission: true, ct);
            if (mission is null || mission.ProjectId != project || mission.OperatorId != scope.OwnerUserId)
                return DroneUploadAccess.Denied;

            if (role == UserRoleCode.DroneOperator)
                return await CanUploadToDroneMissionAsync(mission, project, actor, ct)
                    ? DroneUploadAccess.Allowed : DroneUploadAccess.Denied;

            if (scope.Purpose != "SURVEY_VIDEO" || !await IsCurrentDroneProjectActorAsync(actor, role, project, ct) ||
                !await HasDroneUploadTableAsync(DroneMissionClipsTable, ct) ||
                !await _context.UploadSessions.AsNoTracking().AnyAsync(session => session.FileId == fileId &&
                    session.SupersededByUploadId == null && session.Status == UploadSessionStatus.Verified, ct))
                return DroneUploadAccess.Denied;
            var attached = await _context.Database.SqlQuery<int>($"""
                SELECT 1 AS [Value] FROM dbo.DroneMissionClips
                WHERE MissionId={missionId.Value} AND VideoFileId={fileId} AND IsCurrent=1
                """).AnyAsync(ct);
            return attached ? DroneUploadAccess.Allowed : DroneUploadAccess.Denied;
        }

        return _context.Database.CurrentTransaction is null ? await MultipartTransactionAsync(Read, token) : await Read(token);
    }

    private async Task GuardDroneUploadCreateAsync(UploadCreatePersistenceRequest request, CancellationToken token)
    {
        if (request.ProjectId is not Guid project || request.TargetId is not Guid missionId ||
            request.Purpose != "SURVEY_VIDEO" || request.MediaType != "video/mp4" ||
            !await HasDroneUploadTableAsync(DroneMissionsTable, token) ||
            !await HasDroneUploadTableAsync(DroneMissionUploadFilesTable, token))
            throw new UploadNotFoundException();
        await MultipartReceiptAuthority.LockAsync(_context, request.ActorUserId, project, token);
        var mission = await ReadDroneUploadMissionAsync(missionId, lockMission: true, token);
        if (mission is null || !await CanUploadToDroneMissionAsync(mission, project, request.ActorUserId, token))
            throw new UploadNotFoundException();
    }

    private async Task<int> BindDroneUploadAsync(Guid missionId, Guid fileId, CancellationToken token)
        => await _context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneMissionUploadFiles(FileId, MissionId) VALUES ({fileId}, {missionId})
            """, token);

    private async Task<bool> TryGuardDroneMultipartAsync(Guid actor, Guid project, FileScope scope, CancellationToken token)
    {
        if (await ReadDroneUploadBindingAsync(scope.FileId, token) is not Guid missionId) return false;
        var mission = await ReadDroneUploadMissionAsync(missionId, lockMission: true, token);
        if (scope.TargetId != missionId || scope.OwnerUserId != actor || mission is null ||
            !await CanUploadToDroneMissionAsync(mission, project, actor, token))
            throw new UploadNotFoundException();
        return true;
    }

    private async Task<Guid?> ReadDroneUploadBindingAsync(Guid fileId, CancellationToken token)
        => await HasDroneUploadTableAsync(DroneMissionUploadFilesTable, token)
            ? await _context.Database.SqlQuery<Guid?>($"""
                SELECT MissionId AS [Value] FROM dbo.DroneMissionUploadFiles WHERE FileId={fileId}
                """).SingleOrDefaultAsync(token)
            : null;

    private Task<DroneUploadMission?> ReadDroneUploadMissionAsync(Guid mission, bool lockMission, CancellationToken token)
        => lockMission ? ReadLockedMissionAsync(mission, token) : ReadMissionAsync(mission, token);

    private Task<DroneUploadMission?> ReadLockedMissionAsync(Guid mission, CancellationToken token)
        => _context.Database.SqlQuery<DroneUploadMission>($"SELECT ProjectId, OperatorId, State FROM dbo.DroneMissions WITH (UPDLOCK,HOLDLOCK) WHERE Id={mission}")
            .SingleOrDefaultAsync(token);

    private Task<DroneUploadMission?> ReadMissionAsync(Guid mission, CancellationToken token)
        => _context.Database.SqlQuery<DroneUploadMission>($"SELECT ProjectId, OperatorId, State FROM dbo.DroneMissions WHERE Id={mission}")
            .SingleOrDefaultAsync(token);

    private Task<bool> HasDroneUploadTableAsync(string table, CancellationToken token)
        => _context.Database.SqlQuery<bool>($"""
            SELECT CAST(CASE WHEN OBJECT_ID({table}, N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync(token);

    private async Task<bool> CanUploadToDroneMissionAsync(DroneUploadMission mission, Guid project, Guid actor, CancellationToken token)
        => mission.ProjectId == project && mission.OperatorId == actor && mission.State == "ACCEPTED" &&
            await IsCurrentDroneProjectActorAsync(actor, UserRoleCode.DroneOperator, project, token);

    private Task<bool> IsCurrentDroneProjectActorAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token)
        => CrewTaskRouteResolver.EligibleAssignees(_context, project, role, _fieldClock.GetUtcNow())
            .AnyAsync(user => user.Id == actor, token);

    private sealed record DroneUploadMission(Guid ProjectId, Guid OperatorId, string State);
}
