using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Processing;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Implementations.Files;

public sealed partial class UploadPersistenceService : IUploadRepository
{
    private const string CreateOperation = "UploadSessionCreated";
    private const string CompleteOperation = "UploadSessionCompleted";
    private readonly RoadGuardDbContext _context;
    private readonly IdempotencyOperationService _idempotency;
    private readonly IUploadObjectStorage _storage;
    private readonly IUploadVerificationSignal? _verificationSignal;

    public UploadPersistenceService(
        RoadGuardDbContext context,
        IdempotencyOperationService idempotency,
        IUploadObjectStorage storage)
    {
        _context = context;
        _idempotency = idempotency;
        _storage = storage;
    }

    public Task<bool> IsCurrentSurveyOperatorAsync(Guid actorUserId, Guid projectId, Guid taskId, bool forUpload, CancellationToken cancellationToken = default)
        => (from task in _context.SurveyRequests.AsNoTracking()
            join assignment in _context.SurveyAssignments.AsNoTracking() on task.Id equals assignment.SurveyRequestId
            where task.Id == taskId && task.ProjectId == projectId && assignment.OperatorUserId == actorUserId && assignment.EndedAt == null
                && (!forUpload || ((task.Status == SurveyRequestStatus.Accepted || task.Status == SurveyRequestStatus.InProgress)
                    && !_context.SurveyRequests.Any(childTask => childTask.ParentTaskId == task.Id)))
            select task.Id).AnyAsync(cancellationToken);

    public async Task<UploadMutationPersistenceResult> CreateAsync(
        UploadCreatePersistenceRequest request,
        CancellationToken cancellationToken = default)
        => await CreateCoreAsync(request, null, cancellationToken);

    public Task<UploadMutationPersistenceResult> CreateOfflineAsync(RoadGuardSystem.Repositories.Offline.OfflineUploadCaptureRequest request,
        CancellationToken cancellationToken = default) => CreateCoreAsync(request.Upload, request, cancellationToken);

    private async Task<UploadMutationPersistenceResult> CreateCoreAsync(UploadCreatePersistenceRequest request,
        RoadGuardSystem.Repositories.Offline.OfflineUploadCaptureRequest? offline, CancellationToken cancellationToken)
    {
        if (request.SizeBytes <= 0 || UploadAdmissionPolicy.MaximumBytes(request.Purpose, request.MediaType) is not { } maximum || request.SizeBytes > maximum)
        {
            return new(UploadPersistenceStatus.InvalidInput, null);
        }

        try
        {
            var outcome = await _idempotency.ExecuteAsync(
                request.ActorUserId,
                request.ProjectId,
                offline is null ? CreateOperation : "OfflineUploadSessionCreated",
                request.IdempotencyKey,
                request.RequestFingerprint,
                async token =>
                {
                    if (offline?.RestartUploadId is Guid failedUploadId)
                    {
                        var replacement = await RestartOfflineMultipartAsync(offline, failedUploadId, token);
                        return (replacement.Id, JsonSerializer.Serialize(ToView(replacement, request.ProjectId, request.TargetId)));
                    }

                    var capture = offline is null ? null : await OfflineUploads.GuardNewUploadAsync(offline, token);
                    if (request.IsDroneMissionUpload) await GuardDroneUploadCreateAsync(request, token);
                    else if (request.ProjectId is null)
                    {
                        if (request.Purpose == FileScope.ProjectHandoverStaging)
                            await GuardHandoverStagingAsync(request.ActorUserId, null, token);
                        else await GuardPrivateAsync(request.ActorUserId, null, token);
                    }
                    else if (offline is null && FieldPurpose(request.Purpose)) await GuardFieldScopeAsync(request.ActorUserId, request.ProjectId.Value, request.TargetId, request.Purpose, true, token);
                    else if (request.Purpose == FieldDiscovery.PhotoPurpose)
                        await GuardDiscoveryPhotoAsync(request.ActorUserId, request.ProjectId.Value, request.TargetId, true, token);
                    var now = _fieldClock.GetUtcNow();
                    var fileId = Guid.NewGuid();
                    var objectKey = $"uploads/{fileId:N}";
                    var file = StoredFile.Create(
                        fileId,
                        objectKey,
                        request.FileName,
                        request.MediaType,
                        request.SizeBytes,
                        request.ChecksumSha256,
                        request.ActorUserId,
                        now,
                        retentionUntil: null);
                    var session = UploadSession.Create(
                        Guid.NewGuid(),
                        fileId,
                        request.ActorUserId,
                        objectKey,
                        request.Purpose == FileScope.ProjectHandoverStaging ? "DOCUMENT" : request.Purpose,
                        request.MediaType,
                        request.SizeBytes,
                        request.ChecksumSha256,
                        request.PartSizeBytes,
                        request.ExpiresAt);
                    _context.Files.Add(file);
                    _context.FileScopes.Add(request.ProjectId is { } projectId
                        ? FileScope.Create(Guid.NewGuid(), fileId, projectId, request.TargetId, request.ActorUserId, request.Purpose, now)
                        : request.Purpose == "REPORT_PHOTO" && request.TargetId is null
                            ? FileScope.CreatePrivate(Guid.NewGuid(), fileId, request.ActorUserId, now)
                            : request.Purpose == FileScope.ProjectHandoverStaging && request.TargetId is null
                                ? FileScope.CreateHandoverStaging(Guid.NewGuid(), fileId, request.ActorUserId, now)
                                : throw new ArgumentException("Invalid private scope."));
                    _context.UploadSessions.Add(session);
                    _context.AuditLogs.Add(AuditLog.Create(
                        Guid.NewGuid(),
                        request.ActorUserId,
                        now,
                        "upload_session_created",
                        "UploadSession",
                        session.Id,
                        null,
                        JsonSerializer.Serialize(new { session.Id, session.FileId, request.ProjectId, request.Purpose }),
                        "Upload session created",
                        "p2-023",
                        request.CorrelationId,
                        ["id", "fileId", "projectId", "purpose"]));
                    await _context.SaveChangesAsync(token);
                    if (request.IsDroneMissionUpload)
                        await BindDroneUploadAsync(request.TargetId!.Value, fileId, token);
                    if (capture is not null)
                    {
                        await OfflineUploads.BindCreatedFileAsync(capture, fileId, session.Id, now, token);
                        await _context.SaveChangesAsync(token);
                    }
                    return (session.Id, JsonSerializer.Serialize(ToView(session, request.ProjectId, request.TargetId)));
                },
                cancellationToken,
                receiptAccessGuard: request.IsDroneMissionUpload ? token => GuardDroneUploadCreateAsync(request, token)
                    : offline is not null ? token => GuardOfflineUploadReceiptAsync(offline, token) : request.ProjectId is null
                    ? request.Purpose == FileScope.ProjectHandoverStaging
                        ? token => GuardHandoverStagingAsync(request.ActorUserId, null, token)
                        : token => GuardPrivateAsync(request.ActorUserId, null, token)
                    : request.Purpose == FieldDiscovery.PhotoPurpose
                        ? token => GuardDiscoveryPhotoAsync(request.ActorUserId, request.ProjectId.Value, request.TargetId, false, token)
                        : FieldPurpose(request.Purpose)
                            ? token => GuardFieldScopeAsync(request.ActorUserId, request.ProjectId.Value, request.TargetId, request.Purpose, false, token) : null);

            if (outcome.Status == IdempotencyOperationStatus.Conflict)
            {
                return new(UploadPersistenceStatus.Conflict, null);
            }

            var view = JsonSerializer.Deserialize<UploadSessionPersistenceView>(outcome.OutcomeJson)
                ?? throw new InvalidOperationException("Upload session replay payload is invalid.");
            return new(outcome.Status == IdempotencyOperationStatus.Replayed ? UploadPersistenceStatus.Replayed : UploadPersistenceStatus.Success, view);
        }
        catch (UploadNotFoundException)
        {
            return new(UploadPersistenceStatus.NotFound, null);
        }
        catch (RoadGuardSystem.Repositories.Offline.OfflineAdmissionRejectedException)
        {
            _context.ChangeTracker.Clear(); return new(UploadPersistenceStatus.NotFound, null);
        }
        catch (ArgumentException)
        {
            return new(UploadPersistenceStatus.InvalidInput, null);
        }
    }

    public async Task<UploadSessionPersistenceView?> GetSessionAsync(Guid uploadId, CancellationToken cancellationToken = default)
    {
        var row = await (
            from session in _context.UploadSessions.AsNoTracking()
            join scope in _context.FileScopes.AsNoTracking() on session.FileId equals scope.FileId
            where session.Id == uploadId
            select new { Session = session, scope.ProjectId, scope.TargetId })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : ToView(row.Session, row.ProjectId, row.TargetId);
    }

    public Task<UploadPersistenceStatus> CancelReporterEvidenceAsync(
        Guid actorUserId, Guid uploadId, CancellationToken cancellationToken = default)
        => CancelAsync(uploadId, (fileId, token) => GuardPrivateAsync(actorUserId, fileId, token),
            UploadPersistenceStatus.NotFound, cancellationToken);

    public Task<UploadPersistenceStatus> CancelProjectUploadAsync(
        Guid actorUserId, UserRoleCode role, Guid uploadId, CancellationToken cancellationToken = default)
        => CancelAsync(uploadId, (fileId, token) => GuardProjectUploadCancelAsync(actorUserId, role, fileId, token),
            UploadPersistenceStatus.Forbidden, cancellationToken);

    private async Task GuardProjectUploadCancelAsync(Guid actorUserId, UserRoleCode role, Guid fileId, CancellationToken token)
    {
        var scope = await _context.FileScopes.AsNoTracking().SingleOrDefaultAsync(row => row.FileId == fileId, token);
        if (scope is null || scope.ProjectId is null || scope.TargetId is null || scope.OwnerUserId != actorUserId)
            throw new UploadNotFoundException();

        var allowedPurpose = role switch
        {
            UserRoleCode.RepairCrew => FieldPurpose(scope.Purpose) || scope.Purpose == FieldDiscovery.PhotoPurpose,
            UserRoleCode.DroneOperator => SurveyPurpose(scope.Purpose),
            _ => false
        };
        if (!allowedPurpose) throw new UploadNotFoundException();

        // Use the same transaction-owned authority and session locks as multipart complete.
        await GuardMultipartAsync(actorUserId, fileId, true, token);
        if (!await _context.Users.AnyAsync(user => user.Id == actorUserId && user.RoleCode == role, token))
            throw new UploadNotFoundException();

        var crewPhoto = role == UserRoleCode.RepairCrew;
        if (!await _context.UploadSessions.AnyAsync(row => row.FileId == fileId && row.Purpose == scope.Purpose &&
            (!crewPhoto || row.MediaType == "image/jpeg" || row.MediaType == "image/png"), token))
            throw new UploadNotFoundException();
    }

    private async Task<UploadPersistenceStatus> CancelAsync(Guid uploadId, Func<Guid, CancellationToken, Task> guard,
        UploadPersistenceStatus denied, CancellationToken cancellationToken)
    {
        try
        {
            return await MultipartTransactionAsync(async token =>
            {
                var fileId = await _context.UploadSessions.AsNoTracking().Where(s => s.Id == uploadId)
                    .Select(s => (Guid?)s.FileId).SingleOrDefaultAsync(token);
                if (fileId is not Guid id) return UploadPersistenceStatus.NotFound;
                await guard(id, token);
                var session = await _context.UploadSessions.SingleAsync(s => s.Id == uploadId, token);
                if (session.Status == UploadSessionStatus.Failed && session.FailureCode == UploadSession.CancelledFailureCode)
                    return UploadPersistenceStatus.Replayed;
                if (session.Status is not (UploadSessionStatus.Pending or UploadSessionStatus.Uploading))
                    return UploadPersistenceStatus.Conflict;

                session.Cancel(DateTimeOffset.UtcNow);
                return UploadPersistenceStatus.Success;
            }, cancellationToken);
        }
        catch (UploadNotFoundException) { return denied; }
    }

    public async Task<UploadPartUrlsPersistenceResult> GetPartUrlsAsync(
        Guid actorUserId,
        Guid? projectId,
        Guid uploadId,
        IReadOnlyList<int> partNumbers,
        string idempotencyKey,
        string requestFingerprint,
        DateTimeOffset now,
        DateTimeOffset urlExpiresAt,
        CancellationToken cancellationToken = default)
        => await GetPartUrlsCoreAsync(actorUserId, projectId, uploadId, partNumbers,
            idempotencyKey, requestFingerprint, now, urlExpiresAt, null, cancellationToken);

    public Task<UploadPartUrlsPersistenceResult> GetPartUrlsAsync(Guid actorUserId, UserRoleCode role,
        Guid? projectId, Guid uploadId, IReadOnlyList<int> partNumbers, string idempotencyKey,
        string requestFingerprint, DateTimeOffset now, DateTimeOffset urlExpiresAt,
        CancellationToken cancellationToken = default)
        => GetPartUrlsCoreAsync(actorUserId, projectId, uploadId, partNumbers, idempotencyKey,
            requestFingerprint, now, urlExpiresAt, role, cancellationToken);

    private async Task<UploadPartUrlsPersistenceResult> GetPartUrlsCoreAsync(
        Guid actorUserId, Guid? projectId, Guid uploadId, IReadOnlyList<int> partNumbers,
        string idempotencyKey, string requestFingerprint, DateTimeOffset now,
        DateTimeOffset urlExpiresAt, UserRoleCode? actorRole, CancellationToken cancellationToken)
    {
        if (partNumbers.Count == 0 || partNumbers.Distinct().Count() != partNumbers.Count || partNumbers.Any(number => number < 1))
        {
            return new(UploadPersistenceStatus.InvalidInput, []);
        }

        UploadSession? session;
        try
        {
            var failure = await CheckPartUrlRequestAsync(actorUserId, projectId, uploadId, partNumbers,
                idempotencyKey, requestFingerprint, now, actorRole, cancellationToken);
            if (failure is not null) return failure;
            session = await _context.UploadSessions.AsNoTracking().SingleAsync(s => s.Id == uploadId, cancellationToken);
        }
        catch (UploadNotFoundException) { return new(UploadPersistenceStatus.NotFound, []); }

        try
        {
            await EnsureMultipartAsync(actorUserId, projectId, uploadId, idempotencyKey, now, cancellationToken);
            _context.ChangeTracker.Clear();
            var outcome = await _idempotency.ExecuteAsync(
                actorUserId,
                projectId,
                "UploadPartUrlsIssued",
                idempotencyKey,
                requestFingerprint,
                async token =>
                {
                    {
                        await GuardMultipartAsync(actorUserId, session.FileId, token);
                        // A competing operation may have won while the authority lock
                        // was acquired. Do not initiate another multipart before recovery.
                        var won = await _context.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(r =>
                            r.ActorUserId == actorUserId && r.ProjectId == projectId && r.Operation == "UploadPartUrlsIssued"
                            && r.IdempotencyKey == idempotencyKey, token);
                        if (won is not null)
                        {
                            if (won.RequestFingerprint != requestFingerprint) throw new PartUrlKeyConflictException();
                            return (won.OperationId, won.OutcomeJson);
                        }
                    }
                    await GuardMultipartAsync(actorUserId, session.FileId, true, token);
                    var current = await _context.UploadSessions.SingleOrDefaultAsync(candidate => candidate.Id == uploadId, token)
                        ?? throw new UploadNotFoundException();
                    if (string.IsNullOrWhiteSpace(current.StorageUploadId))
                        throw new FileStorageException(FileStorageErrorCodes.StorageUnavailable, "Multipart recovery pending.");
                    if (current.Status != UploadSessionStatus.Uploading || PartUrlNow(now) >= current.ExpiresAt)
                        throw new UploadPartConflictException();
                    var issued = await _context.UploadParts
                        .Where(part => part.UploadSessionId == current.Id && partNumbers.Contains(part.PartNumber))
                        .ToDictionaryAsync(part => part.PartNumber, token);
                    foreach (var partNumber in partNumbers)
                    {
                        if (!issued.TryGetValue(partNumber, out var row))
                        {
                            row = UploadPart.Create(Guid.NewGuid(), current.Id, partNumber);
                            _context.UploadParts.Add(row);
                        }

                        row.RecordUrl(now, urlExpiresAt);
                    }

                    await _context.SaveChangesAsync(token);
                    return (Guid.NewGuid(), JsonSerializer.Serialize(new UploadPartUrlReceipt(
                        current.ObjectKey,
                        current.StorageUploadId!,
                        partNumbers.OrderBy(number => number).ToArray(),
                        urlExpiresAt)));
                },
                cancellationToken,
                receiptAccessGuard: async token =>
                {
                    await GuardMultipartAsync(actorUserId, session.FileId, token);
                    if (await IsCancelledAsync(uploadId, token)) throw new UploadPartConflictException();
                });
            if (outcome.Status == IdempotencyOperationStatus.Conflict)
                return new(UploadPersistenceStatus.PartUrlsIdempotencyConflict, []);

            var receipt = JsonSerializer.Deserialize<UploadPartUrlReceipt>(outcome.OutcomeJson)
                ?? throw new InvalidOperationException("Upload part URL replay payload is invalid.");
            var before = await CheckPartUrlRequestAsync(actorUserId, projectId, uploadId, partNumbers,
                idempotencyKey, requestFingerprint, now, actorRole, cancellationToken);
            if (before is not null) return before;
            var parts = await _storage.PresignPartsAsync(receipt.ObjectKey, receipt.StorageUploadId,
                receipt.PartNumbers, receipt.ExpiresAt, cancellationToken);
            var after = await CheckPartUrlRequestAsync(actorUserId, projectId, uploadId, partNumbers,
                idempotencyKey, requestFingerprint, now, actorRole, cancellationToken);
            if (after is not null) return after;
            return new(outcome.Status == IdempotencyOperationStatus.Replayed ? UploadPersistenceStatus.Replayed : UploadPersistenceStatus.Success, parts);
        }
        catch (FileStorageException)
        {
            // A genuine provider failure remains 503, including a lost cleanup ACK after
            // a durable terminal marker. Check current authority but never reinterpret the
            // storage exception as proof of receipt expiry or successful cleanup.
            try
            {
                await CheckPartUrlRequestAsync(actorUserId, projectId, uploadId, partNumbers,
                    idempotencyKey, requestFingerprint, now, actorRole, cancellationToken);
                return new(UploadPersistenceStatus.StorageUnavailable, []);
            }
            catch (UploadNotFoundException) { return new(UploadPersistenceStatus.NotFound, []); }
        }
        catch (UploadNotFoundException) { return new(UploadPersistenceStatus.NotFound, []); }
        catch (PartUrlKeyConflictException) { return new(UploadPersistenceStatus.PartUrlsIdempotencyConflict, []); }
        catch (UploadPartConflictException)
        {
            try
            {
                return await CheckPartUrlRequestAsync(actorUserId, projectId, uploadId, partNumbers,
                    idempotencyKey, requestFingerprint, now, actorRole, cancellationToken)
                    ?? new(UploadPersistenceStatus.PartUrlsMultipartConflict, []);
            }
            catch (UploadNotFoundException) { return new(UploadPersistenceStatus.NotFound, []); }
        }
    }

    private DateTimeOffset PartUrlNow(DateTimeOffset observed)
    {
        var current = _fieldClock.GetUtcNow();
        return current > observed ? current : observed;
    }

    // The same authority/session lock used by complete/cancel protects both checks.
    // Storage signing stays outside SQL; a racing transition/revocation discards its URLs.
    private Task<UploadPartUrlsPersistenceResult?> CheckPartUrlRequestAsync(Guid actor, Guid? project,
        Guid upload, IReadOnlyList<int> requestedParts, string key, string fingerprint,
        DateTimeOffset observed, UserRoleCode? actorRole, CancellationToken cancellationToken)
        => MultipartTransactionAsync<UploadPartUrlsPersistenceResult?>(async token =>
        {
            var file = await _context.UploadSessions.AsNoTracking().Where(s => s.Id == upload)
                .Select(s => (Guid?)s.FileId).SingleOrDefaultAsync(token) ?? throw new UploadNotFoundException();
            if (!await _context.FileScopes.AsNoTracking().AnyAsync(s => s.FileId == file && s.ProjectId == project, token))
                throw new UploadNotFoundException();
            await GuardMultipartAsync(actor, file, true, token);
            if (actorRole is { } authenticatedRole && !await _context.Users.AsNoTracking()
                .AnyAsync(u => u.Id == actor && u.RoleCode == authenticatedRole, token))
                throw new UploadNotFoundException();
            var current = await _context.UploadSessions.AsNoTracking().SingleAsync(s => s.Id == upload, token);
            var partCount = (current.ExpectedSizeBytes - 1) / current.PartSizeBytes + 1;
            if (requestedParts.Any(n => n > partCount)) return new(UploadPersistenceStatus.InvalidInput, []);
            var saved = await _context.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(r =>
                r.ActorUserId == actor && r.ProjectId == project && r.Operation == "UploadPartUrlsIssued"
                && r.IdempotencyKey == key, token);
            // A different intent never receives metadata belonging to the saved intent.
            if (saved is not null && saved.RequestFingerprint != fingerprint)
                return new(UploadPersistenceStatus.PartUrlsIdempotencyConflict, []);
            var checkedNow = PartUrlNow(observed);
            var status = current.Status.ToString().ToUpperInvariant();
            if (current.Status is not (UploadSessionStatus.Pending or UploadSessionStatus.Uploading) || checkedNow >= current.ExpiresAt)
            {
                var reason = current.Status == UploadSessionStatus.Failed && current.FailureCode == UploadSession.CancelledFailureCode
                    ? UploadSession.CancelledFailureCode : checkedNow >= current.ExpiresAt ? "session_expired" : status.ToLowerInvariant();
                if (checkedNow < current.ExpiresAt && current.Purpose is "BEFORE" or "AFTER" &&
                    current.IsRestartableMultipartFailure() &&
                    await _context.Set<RoadGuardSystem.BusinessObjects.Offline.OfflineEvidenceCaptureReference>()
                        .AnyAsync(capture => capture.FileId == file, token))
                    reason = UploadSession.RestartRequiredFailureCode;
                return new(UploadPersistenceStatus.PartUrlsSessionUnavailable, [],
                    new(upload, null, null, checkedNow, false, status, reason));
            }
            if (saved is null) return null;
            var receipt = JsonSerializer.Deserialize<UploadPartUrlReceipt>(saved.OutcomeJson)
                ?? throw new InvalidOperationException("Upload part URL replay payload is invalid.");
            if (current.Status != UploadSessionStatus.Uploading || current.ObjectKey != receipt.ObjectKey ||
                current.StorageUploadId != receipt.StorageUploadId ||
                !requestedParts.OrderBy(n => n).SequenceEqual(receipt.PartNumbers))
                return new(UploadPersistenceStatus.PartUrlsMultipartConflict, [],
                    new(upload, null, null, checkedNow, false, status, "multipart_mismatch"));
            if (checkedNow >= receipt.ExpiresAt)
                return new(UploadPersistenceStatus.PartUrlsExpired, [],
                    new(upload, receipt.PartNumbers, receipt.ExpiresAt, checkedNow, true, status, "receipt_expired"));
            return null;
        }, cancellationToken);

    private sealed class PartUrlKeyConflictException : Exception;

    public async Task<UploadMutationPersistenceResult> CompleteAsync(
        UploadCompletePersistenceRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var outcome = await _idempotency.ExecuteAsync(
                request.ActorUserId,
                request.ProjectId,
                CompleteOperation,
                request.IdempotencyKey,
                request.RequestFingerprint,
                async token =>
                {
                    var fileId = await _context.UploadSessions.AsNoTracking().Where(s => s.Id == request.UploadId)
                        .Select(s => (Guid?)s.FileId).SingleOrDefaultAsync(token);
                    await GuardMultipartAsync(request.ActorUserId, fileId, true, token);
                    var session = await _context.UploadSessions.SingleOrDefaultAsync(candidate => candidate.Id == request.UploadId, token)
                        ?? throw new UploadNotFoundException();
                    if (session.Status == UploadSessionStatus.Failed && session.FailureCode == UploadSession.CancelledFailureCode)
                        throw new UploadPartConflictException();
                    var scope = await _context.FileScopes.AsNoTracking().SingleAsync(candidate => candidate.FileId == session.FileId, token);
                    if (!string.Equals(session.ExpectedChecksumSha256, request.ChecksumSha256, StringComparison.Ordinal))
                    {
                        throw new ArgumentException("Upload checksum does not match session expectation.");
                    }

                    var expectedPartCount = (session.ExpectedSizeBytes - 1) / session.PartSizeBytes + 1;
                    if (request.Parts.Count != expectedPartCount || request.Parts.Select(part => part.PartNumber).Distinct().Count() != expectedPartCount || request.Parts.Any(part => part.PartNumber < 1 || part.PartNumber > expectedPartCount))
                    {
                        throw new ArgumentException("Upload parts are incomplete.");
                    }

                    if (!session.RowVersion.SequenceEqual(Convert.FromBase64String(request.ExpectedVersion)))
                    {
                        throw new UploadConcurrencyException();
                    }

                    var issued = await _context.UploadParts.Where(part => part.UploadSessionId == session.Id)
                        .ToDictionaryAsync(part => part.PartNumber, token);
                    session.StartVerification(request.ExpectedVersion, DateTimeOffset.UtcNow);
                    foreach (var completedPart in request.Parts)
                    {
                        if (!issued.TryGetValue(completedPart.PartNumber, out var part))
                            throw new ArgumentException("Upload part was not issued.");
                        part.RecordCompletion(completedPart.ETag);
                    }

                    var now = _fieldClock.GetUtcNow();
                    _context.AuditLogs.Add(AuditLog.Create(
                        Guid.NewGuid(), request.ActorUserId, now, "upload_verification_requested", "UploadSession", session.Id,
                        null, JsonSerializer.Serialize(new { session.Id, session.FileId }), "Upload verification requested", "p2-025", request.CorrelationId,
                        ["id", "fileId"]));
                    await _context.SaveChangesAsync(token);
                    return (Guid.NewGuid(), JsonSerializer.Serialize(ToView(session, scope.ProjectId)));
                },
                cancellationToken,
                receiptAccessGuard: async token =>
                {
                    var fileId = await _context.UploadSessions.AsNoTracking().Where(s => s.Id == request.UploadId)
                        .Select(s => (Guid?)s.FileId).SingleOrDefaultAsync(token);
                    await GuardMultipartAsync(request.ActorUserId, fileId, token);
                    if (await IsCancelledAsync(request.UploadId, token)) throw new UploadPartConflictException();
                });

            if (outcome.Status == IdempotencyOperationStatus.Conflict)
            {
                return new(UploadPersistenceStatus.Conflict, null);
            }

            var view = JsonSerializer.Deserialize<UploadSessionPersistenceView>(outcome.OutcomeJson)
                ?? throw new InvalidOperationException("Upload completion replay payload is invalid.");
            // The transaction has committed, or the request was authorized as a replay.
            if (view.Status == "VERIFYING") _verificationSignal?.Notify(view.Id);
            return new(outcome.Status == IdempotencyOperationStatus.Replayed ? UploadPersistenceStatus.Replayed : UploadPersistenceStatus.Success, view);
        }
        catch (UploadNotFoundException)
        {
            return new(UploadPersistenceStatus.NotFound, null);
        }
        catch (UploadPartConflictException)
        {
            return new(UploadPersistenceStatus.Conflict, null);
        }
        catch (FormatException)
        {
            return new(UploadPersistenceStatus.ConcurrencyConflict, null);
        }
        catch (UploadConcurrencyException)
        {
            return new(UploadPersistenceStatus.ConcurrencyConflict, null);
        }
        catch (InvalidOperationException)
        {
            return new(UploadPersistenceStatus.Conflict, null);
        }
        catch (ArgumentException)
        {
            return new(UploadPersistenceStatus.InvalidInput, null);
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            return new(UploadPersistenceStatus.ConcurrencyConflict, null);
        }
    }

    public Task<bool> IsHandoverDocumentFileAsync(Guid project, Guid fileId, CancellationToken token)
        => _context.HandoverDocuments.AsNoTracking().AnyAsync(row => row.ProjectId == project && row.FileId == fileId, token);

    public Task<Stream> OpenFileRangeAsync(string objectKey, long first, long last, CancellationToken token = default)
        => _storage is IRangedUploadObjectStorage ranged ? ranged.OpenRangeAsync(objectKey, first, last, token)
            : throw new FileStorageException(FileStorageErrorCodes.StorageUnavailable, "Storage ranges are not supported.");

    public async Task<bool> IsSubmittedSurveyVideoAsync(Guid project, Guid task, Guid file, CancellationToken token = default)
    {
        var manifests = await (from dataset in _context.SurveyDataVersions.AsNoTracking()
                               join survey in _context.Surveys.AsNoTracking() on dataset.SurveyId equals survey.Id
                               where survey.ProjectId == project && survey.SurveyRequestId == task
                               select dataset.SourceManifest).ToArrayAsync(token);
        foreach (var manifest in manifests)
        {
            try
            {
                using var document = JsonDocument.Parse(manifest);
                if (document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.EnumerateArray().Any(row =>
                    row.ValueKind == JsonValueKind.Object && row.TryGetProperty("fileId", out var id) &&
                    id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var value) && value == file)) return true;
            }
            catch (JsonException) { /* Ambiguous legacy source is not playback authority. */ }
        }
        return false;
    }

    public async Task<FileMetadataPersistenceView?> GetFileMetadataAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var row = await (
            from file in _context.Files.AsNoTracking()
            join scope in _context.FileScopes.AsNoTracking() on file.Id equals scope.FileId
            join session in _context.UploadSessions.AsNoTracking() on file.Id equals session.FileId
            where file.Id == fileId && session.SupersededByUploadId == null
            select new { File = file, Scope = scope, Session = session })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            // Worker-generated frames have no UploadSession. Only completed, matching
            // provenance can establish their project and read authority.
            var frame = await (from file in _context.Files.AsNoTracking()
                               join proof in _context.Set<AiDetectionProvenance>().AsNoTracking() on file.Id equals proof.FrameFileId
                               join result in _context.Set<AiResultProvenance>().AsNoTracking() on proof.ResultId equals result.Id
                               join run in _context.Set<AiMockRun>().AsNoTracking() on proof.RunId equals run.Id
                               where file.Id == fileId && run.Status == "SUCCEEDED" && run.ResultId == result.Id
                                   && result.RunId == run.Id && result.ProcessingJobId == run.ProcessingJobId
                                   && result.AttemptId == run.AttemptId && result.ManifestHash == run.ManifestHash
                                   && proof.FrameFileVersion == file.Checksum
                               select new { File = file, run.ProjectId, run.CreatedBy, RunId = run.Id })
                .SingleOrDefaultAsync(cancellationToken);
            if (frame is null)
            {
                var real = await (from file in _context.Files.AsNoTracking()
                                  join artifact in _context.Set<RoadGuardSystem.BusinessObjects.Processing.Worker.AiWorkerArtifact>().AsNoTracking() on file.Id equals artifact.FileId
                                  join work in _context.Set<RoadGuardSystem.BusinessObjects.Processing.Worker.AiVideoWorkItem>().AsNoTracking() on artifact.WorkItemId equals work.Id
                                  join job in _context.ProcessingJobs.AsNoTracking() on work.ProcessingJobId equals job.Id
                                  where file.Id == fileId && artifact.Kind == "FRAME" && artifact.AttemptId == work.CurrentAttemptId &&
                                      work.State == RoadGuardSystem.BusinessObjects.Processing.Worker.AiVideoWorkState.Ingested &&
                                      job.Mode == "REAL" && job.Status == ProcessingJobStatus.Completed && job.ProjectId == work.ProjectId &&
                                      file.Checksum == artifact.Sha256 && file.SizeBytes == artifact.Bytes && file.MimeType == "image/jpeg" &&
                                      !_context.ProcessingAttempts.Any(a => a.ProcessingJobId == job.Id && a.Id != work.CurrentAttemptId &&
                                          a.AttemptNo > _context.ProcessingAttempts.Where(current => current.Id == work.CurrentAttemptId).Select(current => current.AttemptNo).First())
                                  select new { File = file, work.ProjectId, WorkId = work.Id, Work = work }).SingleOrDefaultAsync(cancellationToken);
                if (real is not null)
                {
                    try { await new RoadGuardSystem.Repositories.Implementations.Processing.AiVideoWorkRepository(_context).ReadSourceAsync(real.Work, cancellationToken); }
                    catch (InvalidOperationException) { return null; }
                }
                return real is null ? null : new(real.File.Id, Guid.Empty, real.ProjectId, real.File.StorageUri,
                    "VERIFIED", real.File.Checksum, real.File.MimeType, real.File.SizeBytes, real.File.Checksum, "AI_REAL_FRAME", real.WorkId,
                    real.File.OriginalName);
            }
            return new FileMetadataPersistenceView(
                frame.File.Id, frame.CreatedBy, frame.ProjectId, frame.File.StorageUri,
                "VERIFIED", frame.File.Checksum, frame.File.MimeType, frame.File.SizeBytes,
                frame.File.Checksum, "AI_FRAME", frame.RunId, frame.File.OriginalName);
        }
        return new FileMetadataPersistenceView(
                row.File.Id,
                row.Scope.OwnerUserId,
                row.Scope.ProjectId,
                row.File.StorageUri,
                row.Session.Status.ToString().ToUpperInvariant(),
                row.File.Checksum,
                row.File.MimeType,
                row.File.SizeBytes,
                Convert.ToBase64String(row.Session.RowVersion), row.Scope.Purpose, row.Scope.TargetId, row.File.OriginalName);
    }

    private async Task GuardHandoverStagingAsync(Guid actor, Guid? fileId, CancellationToken token)
    {
        await MultipartReceiptAuthority.LockAsync(_context, actor, null, token);
        if (!await new RoadGuardSystem.Repositories.Integration.AnhHuyFactsRepository(_context)
            .IsCurrentActorAsync(actor, UserRoleCode.Supervisor, token)) throw new UploadNotFoundException();
        if (fileId is not Guid id) return;
        await _context.Files.FromSqlInterpolated($"SELECT * FROM [Files] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={id}").AsNoTracking().ToListAsync(token);
        var scope = await _context.FileScopes.FromSqlInterpolated($"SELECT * FROM [FileScopes] WITH (UPDLOCK,HOLDLOCK) WHERE [FileId]={id}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        var session = await _context.UploadSessions.FromSqlInterpolated(
            $"SELECT * FROM [UploadSessions] WITH (UPDLOCK,HOLDLOCK) WHERE [FileId]={id} AND [SupersededByUploadId] IS NULL")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (scope is not { ProjectId: null, TargetId: null, Purpose: FileScope.ProjectHandoverStaging } ||
            session is not { Purpose: "DOCUMENT" } || scope.OwnerUserId != actor || session.OwnerUserId != actor)
            throw new UploadNotFoundException();
    }

    private async Task GuardPrivateAsync(Guid actor, Guid? fileId, CancellationToken token)
    {
        if (_context.Database.CurrentTransaction is null) throw new InvalidOperationException("Private receipt requires its scoped transaction.");
        await MultipartReceiptAuthority.LockAsync(_context, actor, null, token);
        if (!await new RoadGuardSystem.Repositories.Integration.AnhHuyFactsRepository(_context)
            .IsCurrentActorAsync(actor, UserRoleCode.Reporter, token)) throw new UploadNotFoundException();
        if (fileId is not { } id) return;
        await _context.Files.FromSqlInterpolated($"SELECT * FROM [Files] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={id}").AsNoTracking().ToListAsync(token);
        var scope = await _context.FileScopes.FromSqlInterpolated($"SELECT * FROM [FileScopes] WITH (UPDLOCK,HOLDLOCK) WHERE [FileId]={id}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        var session = await _context.UploadSessions.FromSqlInterpolated(
            $"SELECT * FROM [UploadSessions] WITH (UPDLOCK,HOLDLOCK) WHERE [FileId]={id} AND [SupersededByUploadId] IS NULL")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (scope is null || session is null || scope.OwnerUserId != actor || session.OwnerUserId != actor
            || scope.ProjectId is not null || scope.TargetId is not null || scope.Purpose != "REPORT_PHOTO") throw new UploadNotFoundException();
    }

    public Task<Stream> OpenFileAsync(string objectKey, CancellationToken cancellationToken = default)
        => _storage.OpenReadAsync(objectKey, cancellationToken);

    public async Task<IReadOnlyList<UploadVerificationCandidate>> GetVerifyingPageAsync(
        UploadVerificationCandidate? after, CancellationToken cancellationToken = default)
    {
        var query = _context.UploadSessions.Where(candidate => candidate.Status == UploadSessionStatus.Verifying);
        if (after is not null)
            query = query.Where(item => item.ExpiresAt > after.ExpiresAt ||
                (item.ExpiresAt == after.ExpiresAt && item.Id.CompareTo(after.Id) > 0));
        return await query
            .OrderBy(candidate => candidate.ExpiresAt)
            .ThenBy(candidate => candidate.Id)
            .Select(candidate => new UploadVerificationCandidate(candidate.Id, candidate.ExpiresAt))
            .Take(UploadVerificationCandidate.PageSize)
            .ToListAsync(cancellationToken);
    }

    public async Task<UploadPersistenceStatus> VerifyNextAsync(CancellationToken cancellationToken = default)
    {
        var id = await _context.UploadSessions
            .Where(candidate => candidate.Status == UploadSessionStatus.Verifying)
            .OrderBy(candidate => candidate.ExpiresAt)
            .ThenBy(candidate => candidate.Id)
            .Select(candidate => candidate.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return id == Guid.Empty ? UploadPersistenceStatus.NotFound : await VerifyAsync(id, cancellationToken);
    }

    public async Task<UploadPersistenceStatus> VerifyAsync(Guid uploadId, CancellationToken cancellationToken = default)
    {
        // The SQL session owns the lock, so no transaction spans the object read. A terminated
        // worker loses its session and the next scan can pick up the unchanged VERIFYING row.
        var db = _context.Database;
        await db.OpenConnectionAsync(cancellationToken);
        try
        {
            var resource = $"RoadGuard.UploadVerification.{uploadId:N}";
            var claim = new Microsoft.Data.SqlClient.SqlParameter("@claim", System.Data.SqlDbType.Int)
            {
                Direction = System.Data.ParameterDirection.Output
            };
            await db.ExecuteSqlInterpolatedAsync(
                $"EXEC {claim} = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=0",
                CancellationToken.None);
            if ((int)claim.Value < 0) return UploadPersistenceStatus.Conflict;
            try
            {
                return await VerifyClaimedAsync(uploadId, cancellationToken);
            }
            finally
            {
                await db.ExecuteSqlInterpolatedAsync(
                    $"EXEC sys.sp_releaseapplock @Resource={resource}, @LockOwner='Session'", CancellationToken.None);
            }
        }
        finally { await db.CloseConnectionAsync(); }
    }

    private async Task<UploadPersistenceStatus> VerifyClaimedAsync(Guid uploadId, CancellationToken cancellationToken)
    {
        var session = await _context.UploadSessions
            .FirstOrDefaultAsync(candidate => candidate.Id == uploadId && candidate.Status == UploadSessionStatus.Verifying, cancellationToken);
        if (session is null)
        {
            return UploadPersistenceStatus.NotFound;
        }

        var parts = await _context.UploadParts
            .Where(part => part.UploadSessionId == session.Id)
            .OrderBy(part => part.PartNumber)
            .ToListAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(session.StorageUploadId) || parts.Count == 0 || parts.Any(part => string.IsNullOrWhiteSpace(part.ETag)))
        {
            session.MarkFailed("upload_parts_missing");
            await _context.SaveChangesAsync(cancellationToken);
            return UploadPersistenceStatus.InvalidInput;
        }

        try
        {
            var verification = await _storage.CompleteAndVerifyAsync(
                session.ObjectKey,
                session.StorageUploadId,
                parts.Select(part => new CompletedStoragePart(part.PartNumber, part.ETag!)).ToArray(),
                cancellationToken);
            if (UploadAdmissionPolicy.MaximumBytes(session.Purpose, verification.MimeType) is not { } maximum || verification.SizeBytes > maximum)
            {
                session.MarkFailed("file_limit_or_type_mismatch");
            }
            else if (verification.SizeBytes != session.ExpectedSizeBytes)
            {
                session.MarkFailed("file_size_mismatch");
            }
            else if (!CryptographicOperations.FixedTimeEquals(
                         Convert.FromHexString(verification.ChecksumSha256),
                         Convert.FromHexString(session.ExpectedChecksumSha256)))
            {
                session.MarkFailed("file_checksum_mismatch");
            }
            else if (!string.Equals(verification.MimeType, session.MediaType, StringComparison.OrdinalIgnoreCase))
            {
                session.MarkFailed("file_mime_mismatch");
            }
            else
            {
                if (session.IsReplacementAttempt())
                    await PublishReplacementAsync(session, cancellationToken);
                session.MarkVerified();
            }

            await _context.SaveChangesAsync(cancellationToken);
            return UploadPersistenceStatus.Success;
        }
        catch (FileStorageException)
        {
            _context.ChangeTracker.Clear();
            return UploadPersistenceStatus.StorageUnavailable;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another worker persisted the terminal outcome. Never overwrite it or report a
            // transient storage/read failure as invalid evidence.
            _context.ChangeTracker.Clear();
            return UploadPersistenceStatus.Conflict;
        }
    }

    private static UploadSessionPersistenceView ToView(UploadSession session, Guid? projectId, Guid? targetId = null)
        => new(
            session.Id,
            session.FileId,
            session.OwnerUserId,
            projectId,
            session.ObjectKey,
            session.Status.ToString().ToUpperInvariant(),
            session.PartSizeBytes,
            session.ExpiresAt,
            Convert.ToBase64String(session.RowVersion), session.Purpose, targetId);

    private sealed class UploadNotFoundException : Exception;

    private sealed class UploadConcurrencyException : Exception;
    private sealed class UploadPartConflictException : Exception;

    private Task<bool> IsCancelledAsync(Guid uploadId, CancellationToken token)
        => _context.UploadSessions.AsNoTracking().AnyAsync(s => s.Id == uploadId &&
            s.Status == UploadSessionStatus.Failed && s.FailureCode == UploadSession.CancelledFailureCode, token);

    private sealed record UploadPartUrlReceipt(
        string ObjectKey,
        string StorageUploadId,
        IReadOnlyList<int> PartNumbers,
        DateTimeOffset ExpiresAt);
}
