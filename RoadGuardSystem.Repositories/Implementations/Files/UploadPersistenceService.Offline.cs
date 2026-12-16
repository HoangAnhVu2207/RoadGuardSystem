using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Options;
using RoadGuardSystem.Repositories.Storage;

namespace RoadGuardSystem.Repositories.Implementations.Files;

public sealed partial class UploadPersistenceService
{
    public async Task<bool> IsCurrentOfflineFileActorAsync(Guid actor, RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode role,
        Guid fileId, CancellationToken token = default)
    {
        async Task<bool> Read(CancellationToken ct)
        {
            var capture = await _context.Set<RoadGuardSystem.BusinessObjects.Offline.OfflineEvidenceCaptureReference>()
                .AsNoTracking().SingleOrDefaultAsync(row => row.FileId == fileId && row.ActualUploaderId == actor, ct);
            var crew = capture is null && role == UserRoleCode.RepairCrew
                ? await OfflineAdmissionValidator.FindCrewUploadByFileAsync(_context, fileId, ct) : null;
            if (capture is null && (crew is null || crew.CrewId != actor)) return false;
            if (crew?.Purpose == CrewTaskCaptureDeclaration.CurrentConditionPurpose &&
                (!await CrewIncidentCaptureScope.HasSchemaAsync(_context, ct) ||
                 !await CrewIncidentCaptureScope.IsOpenAttemptAsync(_context, crew.ProjectId, crew.TaskId,
                     crew.AssignmentId, crew.Round, crew.ClientResultId, crew.CapturedAt, ct)))
                return false;
            var project = capture?.ProjectId ?? crew!.ProjectId;
            var task = capture?.TaskId ?? crew!.TaskId;
            var admission = capture?.AdmissionId ?? crew!.AdmissionId;
            var origin = capture?.CaptureOriginId ?? crew!.CaptureOriginId;
            var purpose = capture?.Purpose ?? crew!.Purpose;
            var mediaType = capture?.MediaType ?? crew!.MediaType;
            var checksum = capture?.Checksum ?? crew!.ChecksumSha256;
            var file = await _context.Files.AsNoTracking().SingleOrDefaultAsync(row => row.Id == fileId, ct);
            if (file is null) return false;
            var session = await _context.UploadSessions.AsNoTracking().SingleOrDefaultAsync(row =>
                row.FileId == fileId && row.SupersededByUploadId == null, ct);
            if (session is null) return false;
            var request = new UploadCreatePersistenceRequest(actor, project, task, purpose, file.OriginalName, mediaType,
                file.SizeBytes, checksum, session.PartSizeBytes, session.ExpiresAt, "read", "read", null);
            try
            {
                await OfflineUploads.GuardCommittedUploadAsync(new(project, task, admission, origin, actor, role, request),
                    fileId, session.Id, ct);
                return true;
            }
            catch (OfflineAdmissionRejectedException) { return false; }
        }
        return _context.Database.CurrentTransaction is not null ? await Read(token) : await MultipartTransactionAsync(Read, token);
    }
    private IOfflineUploadAdmissionValidator OfflineUploads => _offlineUploads ?? throw new InvalidOperationException("Offline upload admission is not configured.");
    private readonly IOfflineUploadAdmissionValidator? _offlineUploads;
    public UploadPersistenceService(RoadGuardDbContext db, IdempotencyOperationService receipts,
        IUploadObjectStorage storage, IOptions<UploadSessionOptions> options, TimeProvider clock,
        IOfflineUploadAdmissionValidator offline, IUploadVerificationSignal? signal = null) : this(db, receipts, storage, options, clock)
    {
        _offlineUploads = offline;
        _verificationSignal = signal;
    }

    private async Task PublishReplacementAsync(UploadSession session, CancellationToken token)
    {
        var fileKey = await _context.Files.AsNoTracking().Where(file => file.Id == session.FileId)
            .Select(file => file.StorageUri).SingleAsync(token);
        if (_storage is not IOfflineUploadPublicationStorage storage || fileKey != $"uploads/{session.FileId:N}")
            throw new FileStorageException(FileStorageErrorCodes.StorageUnavailable, "Verified image publication is unavailable.");

        // Retries copy the same verified bytes. Keep the attempt object until SQL records the
        // outcome so a crash after the copy can resume from the attempt and verify again.
        await storage.PublishVerifiedImageAsync(session.ObjectKey, fileKey, token);
    }

    private async Task GuardOfflineUploadReceiptAsync(OfflineUploadCaptureRequest request, CancellationToken token)
    {
        var receipt = await _context.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(row =>
            row.ActorUserId == request.CurrentActorId && row.ProjectId == request.ProjectId &&
            row.Operation == "OfflineUploadSessionCreated" && row.IdempotencyKey == request.Upload.IdempotencyKey, token);
        if (receipt is null)
        {
            if (request.RestartUploadId is Guid failedId)
                await GuardOfflineMultipartRestartAsync(request, failedId, token);
            else
                await OfflineUploads.GuardNewUploadAsync(request, token);
            return;
        }
        var view = JsonSerializer.Deserialize<UploadSessionPersistenceView>(receipt.OutcomeJson)
            ?? throw new InvalidOperationException("Stored offline upload outcome is invalid.");
        await OfflineUploads.GuardCommittedUploadAsync(request, view.FileId, view.Id, token);
    }

    private async Task<UploadSession> GuardOfflineMultipartRestartAsync(OfflineUploadCaptureRequest request,
        Guid uploadId, CancellationToken token)
    {
        await MultipartReceiptAuthority.LockAsync(_context, request.CurrentActorId, request.ProjectId, token);
        var source = await _context.UploadSessions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == uploadId, token)
            ?? throw new UploadNotFoundException();
        await OfflineUploads.GuardCommittedUploadAsync(request, source.FileId, source.Id, token);
        if (source.Purpose is not ("BEFORE" or "AFTER" or CrewTaskCaptureDeclaration.CurrentConditionPurpose) || !source.IsRestartableMultipartFailure() ||
            _fieldClock.GetUtcNow() >= source.ExpiresAt)
            throw new UploadNotFoundException();

        return source;
    }

    private async Task<UploadSession> RestartOfflineMultipartAsync(OfflineUploadCaptureRequest request,
        Guid uploadId, CancellationToken token)
    {
        var source = await GuardOfflineMultipartRestartAsync(request, uploadId, token);
        if (!RecoveryOptions.OfflineMultipartRestartEnabled)
            throw new UploadNotFoundException();

        if (source.SupersededByUploadId != null)
        {
            var current = await _context.UploadSessions.AsNoTracking().SingleAsync(row =>
                row.FileId == source.FileId && row.SupersededByUploadId == null, token);
            if (current.Status == UploadSessionStatus.Failed || _fieldClock.GetUtcNow() >= current.ExpiresAt)
                throw new UploadNotFoundException();
            return current;
        }

        var id = Guid.NewGuid();
        var replacement = UploadSession.Create(id, source.FileId, source.OwnerUserId,
            UploadSession.ReplacementObjectKey(source.FileId, id), source.Purpose, source.MediaType,
            source.ExpectedSizeBytes, source.ExpectedChecksumSha256, source.PartSizeBytes, source.ExpiresAt);
        var previous = await _context.UploadSessions.SingleAsync(row => row.Id == source.Id, token);
        previous.SupersedeWith(replacement.Id);
        _context.UploadSessions.Add(replacement);
        _context.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), request.CurrentActorId, _fieldClock.GetUtcNow(),
            "offline_upload_multipart_restarted", "UploadSession", id, null,
            JsonSerializer.Serialize(new { previousUploadId = source.Id, fileId = source.FileId, request.AdmissionId, request.CaptureOriginId }),
            "Offline evidence multipart restarted", "offline-multipart-restart", request.Upload.CorrelationId,
            ["previousUploadId", "fileId", "admissionId", "captureOriginId"]));
        await _context.SaveChangesAsync(token);
        return replacement;
    }
}
