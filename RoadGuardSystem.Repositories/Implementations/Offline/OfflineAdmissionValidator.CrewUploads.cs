using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Offline;

public sealed partial class OfflineAdmissionValidator
{
    internal sealed class CrewUploadBinding
    {
        public Guid AdmissionId { get; set; }
        public Guid SourceId { get; set; }
        public Guid ProjectId { get; set; }
        public Guid TaskId { get; set; }
        public Guid AssignmentId { get; set; }
        public int Round { get; set; }
        public Guid ClientResultId { get; set; }
        public Guid CaptureOriginId { get; set; }
        public Guid CrewId { get; set; }
        public Guid? FileId { get; set; }
        public string Purpose { get; set; } = "";
        public string MediaType { get; set; } = "";
        public string ChecksumSha256 { get; set; } = "";
        public long SizeBytes { get; set; }
        public DateTimeOffset CapturedAt { get; set; }
    }

    private static async Task<bool> HasCrewUploadStorageAsync(RoadGuardDbContext db, CancellationToken token) =>
        await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskCaptureAdmissions', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureUploads', N'U') IS NOT NULL THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(token) == 1;

    internal static async Task<CrewUploadBinding?> FindCrewUploadByFileAsync(RoadGuardDbContext db, Guid fileId,
        CancellationToken token)
    {
        if (!await HasCrewUploadStorageAsync(db, token)) return null;
        return await db.Database.SqlQuery<CrewUploadBinding>($"""
            SELECT a.Id AS AdmissionId, s.Id AS SourceId, s.ProjectId, s.TaskId, s.AssignmentId, s.Round, s.ClientResultId, s.CaptureOriginId, s.CrewId,
                u.FileId, s.Purpose, s.MediaType, s.ChecksumSha256, s.SizeBytes, s.CapturedAt
            FROM dbo.CrewTaskCaptureUploads u
            JOIN dbo.CrewTaskCaptureAdmissions a ON a.Id=u.AdmissionId
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId
            WHERE u.FileId={fileId}
            """).SingleOrDefaultAsync(token);
    }

    private async Task<CrewUploadBinding?> GuardCrewUploadAsync(Guid project, Guid task, Guid admission, Guid captureOrigin,
        Guid actor, UserRoleCode role, bool needsOpenResult, CancellationToken token)
    {
        if (!await HasCrewUploadStorageAsync(_context, token)) return null;
        var known = await _context.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.CrewTaskCaptureAdmissions WHERE Id={admission}
            """).AnyAsync(token);
        if (!known) return null;

        await MultipartReceiptAuthority.LockAsync(_context, actor, project, token);
        var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
        if (role != UserRoleCode.RepairCrew || !await new AnhHuyFactsRepository(_context).IsCurrentActorAsync(actor, role, token) ||
            !await _context.ProjectMembers.AnyAsync(m => m.ProjectId == project && m.UserId == actor &&
                m.RoleCode == role && m.Status == ProjectMemberStatus.Active && m.ValidFrom <= today &&
                (m.ValidTo == null || m.ValidTo >= today), token))
            throw new OfflineAdmissionRejectedException(403, "access_forbidden");

        var binding = await _context.Database.SqlQuery<CrewUploadBinding>($"""
            SELECT a.Id AS AdmissionId, s.Id AS SourceId, s.ProjectId, s.TaskId, s.AssignmentId, s.Round, s.ClientResultId, s.CaptureOriginId, s.CrewId,
                u.FileId, s.Purpose, s.MediaType, s.ChecksumSha256, s.SizeBytes, s.CapturedAt
            FROM dbo.CrewTaskCaptureAdmissions a WITH (HOLDLOCK)
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId
            LEFT JOIN dbo.CrewTaskCaptureUploads u WITH (UPDLOCK,HOLDLOCK) ON u.AdmissionId=a.Id
            JOIN dbo.CrewTasks t WITH (HOLDLOCK) ON t.ProjectId=s.ProjectId AND t.Id=s.TaskId
            JOIN dbo.OfflineDeviceRegistrations d WITH (HOLDLOCK) ON d.Id=s.DeviceRegistrationId
            WHERE a.Id={admission} AND s.ProjectId={project} AND s.TaskId={task}
                AND s.CaptureOriginId={captureOrigin} AND s.CrewId={actor} AND t.CrewId=s.CrewId
                AND t.AssignmentId=s.AssignmentId AND t.Round=s.Round AND t.AcceptedAt IS NOT NULL
                AND t.RevisionId=s.RevisionId AND t.SnapshotId=s.SnapshotId AND t.TimeAnchorId=s.TimeAnchorId
                AND t.DeviceRegistrationId=s.DeviceRegistrationId AND t.DeviceId=s.DeviceId
                AND NOT EXISTS (SELECT 1 FROM dbo.OfflineDeviceRevocations r WITH (HOLDLOCK)
                    WHERE r.DeviceRegistrationId=d.Id)
                AND NOT EXISTS (SELECT 1 FROM dbo.OfflineDeviceRegistrations newer WITH (HOLDLOCK)
                    WHERE newer.ProjectId=d.ProjectId AND newer.ActorId=d.ActorId AND newer.DeviceId=d.DeviceId
                        AND newer.Revision>d.Revision)
                AND ({needsOpenResult}=0 OR (t.State='ACCEPTED' AND NOT EXISTS
                    (SELECT 1 FROM dbo.CrewTaskResults result WITH (HOLDLOCK)
                     WHERE result.ProjectId=s.ProjectId AND result.TaskId=s.TaskId AND result.AssignmentId=s.AssignmentId
                       AND result.Round=s.Round AND result.ClientResultId=s.ClientResultId)))
            """).SingleOrDefaultAsync(token) ?? throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        if (needsOpenResult && binding.Purpose == CrewTaskCaptureDeclaration.CurrentConditionPurpose &&
            (!await CrewIncidentCaptureScope.HasSchemaAsync(_context, token) ||
             !await CrewIncidentCaptureScope.IsOpenAttemptAsync(_context, project, task, binding.AssignmentId,
                 binding.Round, binding.ClientResultId, binding.CapturedAt, token)))
            throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        return binding;
    }

    private static void VerifyCrewUploadDeclaration(CrewUploadBinding binding, UploadCreatePersistenceRequest upload)
    {
        if (upload.ActorUserId != binding.CrewId || upload.TargetId != binding.TaskId ||
            upload.ProjectId != binding.ProjectId || upload.Purpose != binding.Purpose ||
            upload.MediaType != binding.MediaType || upload.ChecksumSha256 != binding.ChecksumSha256 ||
            upload.SizeBytes != binding.SizeBytes)
            throw new OfflineAdmissionRejectedException(409, "evidence_version_mismatch");
    }

    private async Task VerifyCommittedCrewUploadAsync(CrewUploadBinding binding, UploadCreatePersistenceRequest request,
        Guid fileId, Guid uploadSessionId, CancellationToken token)
    {
        VerifyCrewUploadDeclaration(binding, request);
        if (binding.FileId != fileId)
            throw new OfflineAdmissionRejectedException(409, "origin_content_conflict");
        var matches = await (from file in _context.Files.AsNoTracking()
                             join scope in _context.FileScopes.AsNoTracking() on file.Id equals scope.FileId
                             join session in _context.UploadSessions.AsNoTracking() on file.Id equals session.FileId
                             where file.Id == fileId && session.Id == uploadSessionId
                             select new { File = file, Scope = scope, Session = session }).SingleOrDefaultAsync(token);
        if (matches is null || matches.Scope.ProjectId != binding.ProjectId || matches.Scope.TargetId != binding.TaskId ||
            matches.Scope.OwnerUserId != binding.CrewId || matches.Scope.Purpose != binding.Purpose ||
            matches.File.UploadedByUserId != binding.CrewId || matches.File.Checksum != binding.ChecksumSha256 ||
            matches.File.MimeType != binding.MediaType || matches.File.SizeBytes != binding.SizeBytes ||
            matches.File.StorageUri != $"uploads/{fileId:N}" || !matches.Session.HasOwnedMultipartKey() ||
            matches.Session.OwnerUserId != binding.CrewId || matches.Session.Purpose != binding.Purpose ||
            matches.Session.ExpectedSizeBytes != binding.SizeBytes || matches.Session.MediaType != binding.MediaType ||
            matches.Session.ExpectedChecksumSha256 != binding.ChecksumSha256)
            throw new OfflineAdmissionRejectedException(409, "evidence_version_mismatch");
    }
}
