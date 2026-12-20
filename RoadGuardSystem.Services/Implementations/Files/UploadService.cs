using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using RoadGuardSystem.DTOs.Files;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Options;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Repositories.Processing;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Services.Implementations.Files;

public sealed class UploadService : IUploadService
{
    private static readonly HashSet<string> Purposes = new(StringComparer.Ordinal)
    {
        "REPORT_PHOTO", "BEFORE", "AFTER", "MEASUREMENT", "SURVEY_VIDEO", "TELEMETRY", "ROUTE_SOURCE", "DOCUMENT",
        UploadAdmissionPolicy.MaintenanceBasis, FieldDiscovery.PhotoPurpose,
        FieldDiscovery.MeasurementPhotoPurpose, FieldDiscovery.AfterPhotoPurpose
    };

    private readonly IUploadRepository _repository;
    private readonly IProjectScopeGuard _scopeGuard;
    private readonly TimeProvider _timeProvider;
    private readonly UploadSessionOptions _options;
    private readonly IAnh02AiRepository? _aiRepository;
    private readonly IFieldDiscoveryRepository? _fieldDiscoveries;

    public UploadService(
        IUploadRepository repository,
        IProjectScopeGuard scopeGuard,
        TimeProvider timeProvider,
        IOptions<UploadSessionOptions> options,
        IAnh02AiRepository? aiRepository = null,
        IFieldDiscoveryRepository? fieldDiscoveries = null)
    {
        _repository = repository;
        _scopeGuard = scopeGuard;
        _timeProvider = timeProvider;
        _options = options.Value;
        _aiRepository = aiRepository;
        _fieldDiscoveries = fieldDiscoveries;
    }

    public async Task<UploadServiceResult> CreateAsync(
        Guid actorUserId,
        UserRoleCode role,
        UploadCreateRequestDto request,
        string idempotencyKey,
        Guid? correlationId,
        CancellationToken cancellationToken = default)
        => await CreateCoreAsync(actorUserId, role, request, idempotencyKey, correlationId, null, cancellationToken);

    public Task<UploadServiceResult> CreateOfflineAsync(Guid actorUserId, UserRoleCode role,
        OfflineUploadCreateRequestDto request, string idempotencyKey, Guid? correlationId, CancellationToken cancellationToken = default)
    {
        if (request is null || request.AdmissionId == Guid.Empty || request.CaptureOriginId == Guid.Empty ||
            request.Upload is null || request.Upload.TargetId is null || !IsFieldPurpose(request.Upload.Purpose) ||
            request.RestartUploadId == Guid.Empty || (request.RestartUploadId.HasValue &&
                request.Upload.Purpose?.Trim().ToUpperInvariant() is not ("BEFORE" or "AFTER")) ||
            role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew)) return Task.FromResult(new UploadServiceResult(UploadServiceStatus.InvalidInput));
        return CreateCoreAsync(actorUserId, role, request.Upload, idempotencyKey, correlationId, request, cancellationToken);
    }

    private async Task<UploadServiceResult> CreateCoreAsync(Guid actorUserId, UserRoleCode role,
        UploadCreateRequestDto request, string idempotencyKey, Guid? correlationId,
        OfflineUploadCreateRequestDto? offline, CancellationToken cancellationToken)
    {
        if (!IsSupportedRole(role))
        {
            return new(UploadServiceStatus.Forbidden);
        }

        if (!IsValidCreate(actorUserId, request, idempotencyKey) || !ValidOptions())
        {
            return new(UploadServiceStatus.InvalidInput);
        }

        if (!await InProjectScopeAsync(actorUserId, role, request.ProjectId!.Value, cancellationToken))
        {
            return new(UploadServiceStatus.Forbidden);
        }

        if (request.Purpose.Trim().Equals(UploadAdmissionPolicy.MaintenanceBasis, StringComparison.OrdinalIgnoreCase) &&
            (role != UserRoleCode.Supervisor || request.TargetId != request.ProjectId))
            return new(UploadServiceStatus.Forbidden);

        if (offline is null && IsFieldPurpose(request.Purpose) && (request.TargetId is not Guid fieldTask ||
            !await _repository.IsCurrentFieldActorAsync(actorUserId, role, request.ProjectId.Value, fieldTask, request.Purpose.Trim().ToUpperInvariant(), true, cancellationToken)))
            return new(UploadServiceStatus.Forbidden);

        if (IsDiscoveryPhoto(request.Purpose) && (role != UserRoleCode.RepairCrew || request.TargetId is not Guid observation ||
            _fieldDiscoveries is null || !await _fieldDiscoveries.CanAccessPointPhotoAsync(actorUserId, role, request.ProjectId.Value,
                observation, request.Purpose.Trim().ToUpperInvariant(), true, cancellationToken)))
            return new(UploadServiceStatus.Forbidden);

        if (IsSurveyPurpose(request.Purpose) && (role != UserRoleCode.DroneOperator || request.TargetId is not { } taskId ||
            !await _repository.IsCurrentSurveyOperatorAsync(actorUserId, request.ProjectId.Value, taskId, true, cancellationToken)))
            return new(UploadServiceStatus.Forbidden);

        var maximum = UploadAdmissionPolicy.MaximumBytes(request.Purpose, request.MediaType);
        if (maximum is null || request.SizeBytes > maximum)
            return new(UploadServiceStatus.InvalidInput, MaxBytes: maximum, ActualBytes: request.SizeBytes);

        var now = _timeProvider.GetUtcNow();
        var normalized = Normalize(request);
        var persistence = new UploadCreatePersistenceRequest(
            actorUserId,
            normalized.ProjectId!.Value,
            normalized.TargetId,
            normalized.Purpose,
            normalized.FileName,
            normalized.MediaType,
            normalized.SizeBytes,
            normalized.ChecksumSha256,
            _options.PartSizeBytes,
            now.AddHours(_options.SessionLifetimeHours),
            idempotencyKey.Trim(),
            Fingerprint($"{normalized.Purpose}|{normalized.ProjectId}|{normalized.TargetId}|{normalized.FileName}|{normalized.MediaType}|{normalized.SizeBytes}|{normalized.ChecksumSha256}"),
            correlationId);
        if (offline is null)
            return MapMutation(await _repository.CreateAsync(persistence, cancellationToken));

        var offlineFingerprint = $"{persistence.RequestFingerprint}|{offline.AdmissionId:D}|{offline.CaptureOriginId:D}";
        if (offline.RestartUploadId is Guid restartId)
            offlineFingerprint += $"|{restartId:D}";
        return MapMutation(await _repository.CreateOfflineAsync(new(normalized.ProjectId!.Value,
            normalized.TargetId!.Value, offline.AdmissionId, offline.CaptureOriginId, actorUserId, role,
            persistence with { RequestFingerprint = Fingerprint(offlineFingerprint) }, offline.RestartUploadId),
            cancellationToken));
    }

    public async Task<UploadServiceResult> CreateHandoverIntentAsync(Guid actor, UserRoleCode role,
        UploadCreateRequestDto request, string key, Guid? correlationId, CancellationToken token)
    {
        if (role != UserRoleCode.Supervisor) return new(UploadServiceStatus.Forbidden);
        if (request.ProjectId is not null || request.TargetId is not null ||
            !string.Equals(request.Purpose?.Trim(), "DOCUMENT", StringComparison.OrdinalIgnoreCase) ||
            !IsValidCreate(actor, request with { ProjectId = actor }, key) || !ValidOptions())
            return new(UploadServiceStatus.InvalidInput);
        var normalized = Normalize(request);
        var maximum = UploadAdmissionPolicy.MaximumBytes(FileScope.ProjectHandoverStaging, normalized.MediaType);
        if (maximum is null || normalized.SizeBytes > maximum)
            return new(UploadServiceStatus.InvalidInput);
        var result = await _repository.CreateAsync(new(actor, null, null, FileScope.ProjectHandoverStaging,
            normalized.FileName, normalized.MediaType, normalized.SizeBytes, normalized.ChecksumSha256, _options.PartSizeBytes,
            _timeProvider.GetUtcNow().AddHours(_options.SessionLifetimeHours), key.Trim(),
            Fingerprint($"{FileScope.ProjectHandoverStaging}|{normalized.FileName}|{normalized.MediaType}|{normalized.SizeBytes}|{normalized.ChecksumSha256}"),
            correlationId), token);
        return MapMutation(result);
    }

    public async Task<UploadServiceStatus> CancelProjectUploadAsync(Guid actorUserId, UserRoleCode role, Guid uploadId,
        CancellationToken cancellationToken = default)
    {
        if (role is not (UserRoleCode.RepairCrew or UserRoleCode.DroneOperator)) return UploadServiceStatus.Forbidden;
        return await _repository.CancelProjectUploadAsync(actorUserId, role, uploadId, cancellationToken) switch
        {
            UploadPersistenceStatus.Success => UploadServiceStatus.Success,
            UploadPersistenceStatus.Replayed => UploadServiceStatus.Replayed,
            UploadPersistenceStatus.Forbidden => UploadServiceStatus.Forbidden,
            UploadPersistenceStatus.NotFound => UploadServiceStatus.NotFound,
            _ => UploadServiceStatus.Conflict
        };
    }

    public async Task<bool> IsOwnWebUploadAsync(Guid actorUserId, UserRoleCode role, Guid uploadId, CancellationToken cancellationToken = default)
    {
        if (role is not (UserRoleCode.Supervisor or UserRoleCode.RepairCrew)) return false;
        var session = await _repository.GetSessionAsync(uploadId, cancellationToken);
        if (session is null || session.OwnerUserId != actorUserId) return false;
        return role == UserRoleCode.Supervisor
            ? UploadAdmissionPolicy.IsProjectDocument(session.Purpose) && session.TargetId == session.ProjectId
            : IsDiscoveryPhoto(session.Purpose);
    }

    public async Task<UploadServiceResult> GetSessionAsync(Guid actorUserId, UserRoleCode role, Guid uploadId, CancellationToken cancellationToken = default)
    {
        var session = await _repository.GetSessionAsync(uploadId, cancellationToken);
        if (session is null) return new(UploadServiceStatus.NotFound);
        if (!IsOwnHandoverStaging(session, actorUserId, role) &&
            !await _repository.IsCurrentOfflineFileActorAsync(actorUserId, role, session.FileId, cancellationToken) &&
            !await CanAccessAssetAsync(actorUserId, role, session.ProjectId, session.Purpose, session.TargetId, false, cancellationToken)) return new(UploadServiceStatus.Forbidden);
        return new(UploadServiceStatus.Success, ToDto(session));
    }

    public async Task<UploadServiceResult> GetPartUrlsAsync(
        Guid actorUserId,
        UserRoleCode role,
        Guid uploadId,
        UploadPartUrlsRequestDto request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || request?.PartNumbers is null) return new(UploadServiceStatus.InvalidInput);
        var session = await _repository.GetSessionAsync(uploadId, cancellationToken);
        if (session is null) return new(UploadServiceStatus.NotFound);
        if (!IsOwnHandoverStaging(session, actorUserId, role) &&
            !await _repository.IsCurrentOfflineFileActorAsync(actorUserId, role, session.FileId, cancellationToken) &&
            !await CanAccessAssetAsync(actorUserId, role, session.ProjectId, session.Purpose, session.TargetId, true, cancellationToken)) return new(UploadServiceStatus.Forbidden);
        var now = _timeProvider.GetUtcNow();
        var urlExpiresAt = now.AddMinutes(_options.SignedPutUrlLifetimeMinutes);
        if (urlExpiresAt > session.ExpiresAt)
        {
            urlExpiresAt = session.ExpiresAt;
        }

        var result = await _repository.GetPartUrlsAsync(
            actorUserId,
            role,
            session.ProjectId,
            uploadId,
            request.PartNumbers,
            idempotencyKey.Trim(),
            Fingerprint($"{uploadId:N}|{string.Join(',', request.PartNumbers.OrderBy(number => number))}"),
            now,
            urlExpiresAt,
            cancellationToken);
        return result.Status switch
        {
            UploadPersistenceStatus.Success or UploadPersistenceStatus.Replayed => new(
                result.Status == UploadPersistenceStatus.Replayed ? UploadServiceStatus.Replayed : UploadServiceStatus.Success,
                PartUrls: new(result.Parts.Select(part => new UploadPartUrlResponseDto(part.PartNumber, part.Url, part.ExpiresAt)).ToArray())),
            UploadPersistenceStatus.PartUrlsExpired or UploadPersistenceStatus.PartUrlsIdempotencyConflict or
                UploadPersistenceStatus.PartUrlsSessionUnavailable or UploadPersistenceStatus.PartUrlsMultipartConflict => new(
                    result.Status switch
                    {
                        UploadPersistenceStatus.PartUrlsExpired => UploadServiceStatus.PartUrlsExpired,
                        UploadPersistenceStatus.PartUrlsIdempotencyConflict => UploadServiceStatus.PartUrlsIdempotencyConflict,
                        UploadPersistenceStatus.PartUrlsSessionUnavailable => UploadServiceStatus.PartUrlsSessionUnavailable,
                        _ => UploadServiceStatus.PartUrlsMultipartConflict
                    }, PartUrlsFailure: result.Failure is { } failure ? new(failure.UploadId, failure.PartNumbers,
                        failure.ExpiresAt, failure.ServerTime, failure.RenewalAllowed, failure.SessionStatus, failure.Reason) : null),
            UploadPersistenceStatus.NotFound => new(UploadServiceStatus.NotFound),
            UploadPersistenceStatus.Conflict => new(UploadServiceStatus.Conflict),
            UploadPersistenceStatus.StorageUnavailable => new(UploadServiceStatus.StorageUnavailable),
            _ => new(UploadServiceStatus.InvalidInput)
        };
    }

    public async Task<UploadServiceResult> CompleteAsync(
        Guid actorUserId,
        UserRoleCode role,
        Guid uploadId,
        UploadCompleteRequestDto request,
        string idempotencyKey,
        string expectedVersion,
        Guid? correlationId,
        CancellationToken cancellationToken = default)
    {
        if (request?.Parts is null || string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(expectedVersion)) return new(UploadServiceStatus.InvalidInput);
        var session = await _repository.GetSessionAsync(uploadId, cancellationToken);
        if (session is null) return new(UploadServiceStatus.NotFound);
        if (!IsOwnHandoverStaging(session, actorUserId, role) &&
            !await _repository.IsCurrentOfflineFileActorAsync(actorUserId, role, session.FileId, cancellationToken) &&
            !await CanAccessAssetAsync(actorUserId, role, session.ProjectId, session.Purpose, session.TargetId, true, cancellationToken,
            requireActiveTask: session.Status is not ("VERIFYING" or "VERIFIED"))) return new(UploadServiceStatus.Forbidden);
        var result = await _repository.CompleteAsync(new UploadCompletePersistenceRequest(
            actorUserId,
            session.ProjectId,
            uploadId,
            expectedVersion.Trim().Trim('"'),
            request.Parts.Select(part => new CompletedStoragePart(part.PartNumber, part.ETag)).ToArray(),
            request.ChecksumSha256,
            idempotencyKey.Trim(),
            Fingerprint($"{uploadId:N}|{expectedVersion}|{request.ChecksumSha256}|{string.Join(',', request.Parts.OrderBy(part => part.PartNumber).Select(part => $"{part.PartNumber}:{part.ETag}"))}"),
            correlationId), cancellationToken);
        return MapMutation(result);
    }

    public async Task<UploadServiceResult> GetFileMetadataAsync(Guid actorUserId, UserRoleCode role, Guid fileId, bool webSession = false, CancellationToken cancellationToken = default)
    {
        var file = await _repository.GetFileMetadataAsync(fileId, cancellationToken);
        if (file is null) return new(UploadServiceStatus.NotFound);
        if (webSession && !await CanReadWebFileAsync(role, file, cancellationToken))
            return new(UploadServiceStatus.Forbidden);
        if (!await CanReadFileAsync(actorUserId, role, file, cancellationToken)) return new(UploadServiceStatus.Forbidden);
        return new(UploadServiceStatus.Success, File: ToDto(file), FilePurpose: file.Purpose);
    }

    public async Task<UploadServiceResult> DownloadAsync(Guid actorUserId, UserRoleCode role, Guid fileId, bool webSession = false, CancellationToken cancellationToken = default)
    {
        var file = await _repository.GetFileMetadataAsync(fileId, cancellationToken);
        if (file is null || file.Status != "VERIFIED") return new(UploadServiceStatus.NotFound);
        if (webSession && !await CanReadWebFileAsync(role, file, cancellationToken))
            return new(UploadServiceStatus.Forbidden);
        if (!await CanReadFileAsync(actorUserId, role, file, cancellationToken)) return new(UploadServiceStatus.Forbidden);
        try
        {
            var stream = await _repository.OpenFileAsync(file.ObjectKey, cancellationToken);
            if (webSession || IsFieldPurpose(file.Purpose) || IsDiscoveryPhoto(file.Purpose) || file.Purpose is "AI_FRAME" or "AI_REAL_FRAME")
            {
                try
                {
                    var fresh = await _repository.GetFileMetadataAsync(fileId, cancellationToken);
                    if (fresh is null || fresh.Status != "VERIFIED" || fresh.Version != file.Version ||
                        (webSession && !await CanReadWebFileAsync(role, fresh, cancellationToken)) ||
                        !await CanReadFileAsync(actorUserId, role, fresh, cancellationToken))
                    { await stream.DisposeAsync(); return new(UploadServiceStatus.Forbidden); }
                }
                catch { await stream.DisposeAsync(); throw; }
            }
            return new(UploadServiceStatus.Success, File: ToDto(file), Content: stream, FilePurpose: file.Purpose);
        }
        catch (FileStorageException)
        {
            return new(UploadServiceStatus.StorageUnavailable);
        }
    }

    public async Task ProcessOneVerificationAsync(CancellationToken cancellationToken = default)
    {
        await _repository.VerifyNextAsync(cancellationToken);
    }

    public async Task<UploadPersistenceStatus> ProcessOneVerificationInRoundAsync(UploadVerificationRound round, CancellationToken cancellationToken = default)
    {
        return await round.ProcessOneAsync(_repository, cancellationToken);
    }

    private async Task<bool> CanReadWebFileAsync(UserRoleCode role, FileMetadataPersistenceView file, CancellationToken token)
        => IsDiscoveryPhoto(file.Purpose) && role is (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew or UserRoleCode.Supervisor) ||
            role is (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew or UserRoleCode.Supervisor) &&
            IsFieldPurpose(file.Purpose) && file.Status == "VERIFIED" && _fieldDiscoveries is not null &&
            await _fieldDiscoveries.OfflinePointFileContextAsync(file.Id, token) is not null ||
            role is (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) &&
            (file.Purpose is "AI_FRAME" or "AI_REAL_FRAME" ||
             (file.Purpose == "SURVEY_VIDEO" && file.Status == "VERIFIED" && file.ProjectId is Guid videoProject &&
              file.TargetId is Guid task && await _repository.IsSubmittedSurveyVideoAsync(videoProject, task, file.Id, token)) ||
             (UploadAdmissionPolicy.IsProjectDocument(file.Purpose) && file.Status == "VERIFIED" &&
              file.ProjectId is Guid project && file.TargetId == project &&
              (file.Purpose == UploadAdmissionPolicy.MaintenanceBasis || await _repository.IsHandoverDocumentFileAsync(project, file.Id, token))));

    private async Task<bool> CanReadFileAsync(Guid actor, UserRoleCode role, FileMetadataPersistenceView file, CancellationToken token)
    {
        if (_fieldDiscoveries is not null && await _fieldDiscoveries.OfflinePointFileContextAsync(file.Id, token) is { } pointFile)
        {
            if (file.ProjectId != pointFile.ProjectId) return false;
            if (await _repository.IsCurrentOfflineFileActorAsync(actor, role, file.Id, token)) return true;
            if (file.Status != "VERIFIED") return false;
            var purpose = pointFile.Purpose switch
            {
                "BEFORE" => FieldDiscovery.PhotoPurpose,
                "MEASUREMENT" => FieldDiscovery.MeasurementPhotoPurpose,
                "AFTER" => FieldDiscovery.AfterPhotoPurpose,
                _ => ""
            };
            if (!pointFile.PointContextEstablished || !await _fieldDiscoveries.CanAccessPointPhotoAsync(actor, role,
                pointFile.ProjectId, pointFile.PointId, purpose, false, token)) return false;
            return role == UserRoleCode.RepairCrew && actor == pointFile.OriginalActorId ||
                role is UserRoleCode.ProjectManager or UserRoleCode.Supervisor &&
                    await _fieldDiscoveries.IsSubmittedPhotoAsync(role, pointFile.ProjectId, pointFile.PointId, file.Id, token);
        }
        if (IsDiscoveryPhoto(file.Purpose))
        {
            if (_fieldDiscoveries is null || file.ProjectId is not Guid discoveryProject || file.TargetId is not Guid observation ||
                !await _fieldDiscoveries.CanAccessPointPhotoAsync(actor, role, discoveryProject, observation, file.Purpose!, false, token))
                return false;
            return role == UserRoleCode.RepairCrew && file.OwnerUserId == actor ||
                role is (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) && file.Status == "VERIFIED" &&
                await _fieldDiscoveries.IsSubmittedPhotoAsync(role, discoveryProject, observation, file.Id, token);
        }

        if (file.Purpose is "AI_FRAME" or "AI_REAL_FRAME")
        {
            if (_aiRepository is null || file.ProjectId is not Guid projectId || file.TargetId is not Guid runId) return false;
            try
            {
                await _aiRepository.AuthorizeAsync(actor, role, projectId, false, token);
                if (file.Purpose == "AI_REAL_FRAME") return true; // SQL metadata already requires current completed REAL provenance.
                return await _aiRepository.GetAsync(projectId, runId, token) is { Status: "SUCCEEDED", ResultId: not null };
            }
            catch (AiRequestException error) when (error.Status is 403 or 404) { return false; }
        }
        return await _repository.IsCurrentOfflineFileActorAsync(actor, role, file.Id, token) || await CanAccessAssetAsync(actor, role, file.ProjectId, file.Purpose, file.TargetId, false, token) ||
            (file.ProjectId is Guid project && IsFieldPurpose(file.Purpose) && await _repository.IsCurrentLegacyFieldFileReaderAsync(actor, role, project, file.Id, file.Purpose!, token));
    }

    public async Task<UploadServiceResult> DownloadRangeAsync(Guid actor, UserRoleCode role, Guid fileId, long first, long last,
        string expectedVersion, bool webSession, CancellationToken token = default)
    {
        var file = await _repository.GetFileMetadataAsync(fileId, token);
        if (file is null || file.Status != "VERIFIED" || file.Purpose != "SURVEY_VIDEO" || file.Version != expectedVersion ||
            first < 0 || last < first || last >= file.SizeBytes) return new(UploadServiceStatus.NotFound);
        if ((webSession && !await CanReadWebFileAsync(role, file, token)) || !await CanReadFileAsync(actor, role, file, token))
            return new(UploadServiceStatus.Forbidden);
        try
        {
            var stream = await _repository.OpenFileRangeAsync(file.ObjectKey, first, last, token);
            try
            {
                var fresh = await _repository.GetFileMetadataAsync(fileId, token);
                if (fresh is null || fresh.Status != "VERIFIED" || fresh.Version != file.Version ||
                    (webSession && !await CanReadWebFileAsync(role, fresh, token)) || !await CanReadFileAsync(actor, role, fresh, token))
                { await stream.DisposeAsync(); return new(UploadServiceStatus.Forbidden); }
                return new(UploadServiceStatus.Success, File: ToDto(fresh), Content: stream);
            }
            catch { await stream.DisposeAsync(); throw; }
        }
        catch (FileStorageException) { return new(UploadServiceStatus.StorageUnavailable); }
    }

    private async Task<bool> CanAccessAssetAsync(Guid actorUserId, UserRoleCode role, Guid? projectId, string? purpose, Guid? targetId, bool mutation, CancellationToken cancellationToken, bool requireActiveTask = true)
    {
        if (projectId is not { } scopedProjectId || !IsSupportedRole(role) || !await InProjectScopeAsync(actorUserId, role, scopedProjectId, cancellationToken)) return false;
        if (purpose == UploadAdmissionPolicy.MaintenanceBasis)
            return targetId == projectId && (role == UserRoleCode.Supervisor || !mutation && role == UserRoleCode.ProjectManager);
        if (IsDiscoveryPhoto(purpose))
            return role == UserRoleCode.RepairCrew && targetId is Guid observation && _fieldDiscoveries is not null &&
                await _fieldDiscoveries.CanAccessPointPhotoAsync(actorUserId, role, scopedProjectId, observation,
                    purpose!.Trim().ToUpperInvariant(), mutation && requireActiveTask, cancellationToken);
        if (IsFieldPurpose(purpose)) return targetId is Guid fieldTask &&
            await _repository.IsCurrentFieldActorAsync(actorUserId, role, scopedProjectId, fieldTask, purpose!.Trim().ToUpperInvariant(), mutation && requireActiveTask, cancellationToken);
        if (!IsSurveyPurpose(purpose)) return true;
        if (!mutation && role is UserRoleCode.Supervisor or UserRoleCode.ProjectManager) return true;
        return role == UserRoleCode.DroneOperator && targetId is { } taskId &&
            await _repository.IsCurrentSurveyOperatorAsync(actorUserId, scopedProjectId, taskId, mutation && requireActiveTask, cancellationToken);
    }

    private static bool IsOwnHandoverStaging(UploadSessionPersistenceView session, Guid actor, UserRoleCode role)
        => role == UserRoleCode.Supervisor && session is { ProjectId: null, TargetId: null, Purpose: "DOCUMENT" } &&
            session.OwnerUserId == actor;

    private static bool IsFieldPurpose(string? purpose) => purpose?.Trim().ToUpperInvariant() is "BEFORE" or "AFTER" or "MEASUREMENT";

    private static bool IsDiscoveryPhoto(string? purpose) =>
        FieldDiscovery.IsPhotoPurpose(purpose);

    private static bool IsSurveyPurpose(string? purpose) => purpose?.Trim().ToUpperInvariant() is "SURVEY_VIDEO" or "TELEMETRY";

    private async Task<bool> InProjectScopeAsync(Guid actorUserId, UserRoleCode role, Guid projectId, CancellationToken cancellationToken)
        => await _scopeGuard.AuthorizeAsync(actorUserId, role, projectId, cancellationToken) is not null;

    private static bool IsSupportedRole(UserRoleCode role)
        => role is UserRoleCode.Supervisor or UserRoleCode.ProjectManager or UserRoleCode.DroneOperator or UserRoleCode.RepairCrew;

    private static bool IsValidCreate(Guid actorUserId, UploadCreateRequestDto? request, string idempotencyKey)
        => actorUserId != Guid.Empty && request is not null && request.ProjectId is not null && request.ProjectId != Guid.Empty &&
           request.SizeBytes > 0 && !string.IsNullOrWhiteSpace(idempotencyKey) &&
           Purposes.Contains(request.Purpose?.Trim().ToUpperInvariant() ?? string.Empty) && ValidMimeType(request.MediaType) &&
           request.FileName is { Length: > 0 and <= 255 } && request.ChecksumSha256 is { Length: 64 } &&
           request.ChecksumSha256.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private bool ValidOptions()
        => _options.PartSizeBytes == 8 * 1024 * 1024 && _options.SessionLifetimeHours == 24 && _options.SignedPutUrlLifetimeMinutes == 15;

    private static bool ValidMimeType(string? value)
        => value is { Length: > 2 and <= 120 } && value.Count(character => character == '/') == 1;

    private static UploadCreateRequestDto Normalize(UploadCreateRequestDto request)
        => request with
        {
            Purpose = request.Purpose.Trim().ToUpperInvariant(),
            FileName = request.FileName.Trim(),
            MediaType = request.MediaType.Trim().ToLowerInvariant(),
            ChecksumSha256 = request.ChecksumSha256.Trim()
        };

    private static UploadServiceResult MapMutation(UploadMutationPersistenceResult result)
        => result.Status switch
        {
            UploadPersistenceStatus.Success => new(UploadServiceStatus.Success, ToDto(result.Session!)),
            UploadPersistenceStatus.Replayed => new(UploadServiceStatus.Replayed, ToDto(result.Session!)),
            UploadPersistenceStatus.NotFound => new(UploadServiceStatus.NotFound),
            UploadPersistenceStatus.ConcurrencyConflict => new(UploadServiceStatus.PreconditionFailed),
            UploadPersistenceStatus.Conflict => new(UploadServiceStatus.Conflict),
            UploadPersistenceStatus.StorageUnavailable => new(UploadServiceStatus.StorageUnavailable),
            _ => new(UploadServiceStatus.InvalidInput)
        };

    private static UploadSessionResponseDto ToDto(UploadSessionPersistenceView view)
        => new(view.Id, view.FileId, view.Status, view.PartSizeBytes, view.ExpiresAt, view.Version);

    private static FileMetadataResponseDto ToDto(FileMetadataPersistenceView view)
        => new(view.Id, view.Status == "VERIFIED" ? "VERIFIED" : view.Status == "FAILED" ? "FAILED" : "PENDING",
            view.ChecksumSha256, view.MediaType, view.SizeBytes, view.Version,
            string.IsNullOrWhiteSpace(view.OriginalName) ? null : view.OriginalName);

    private static string Fingerprint(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
