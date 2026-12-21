using RoadGuardSystem.DTOs.Files;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Services.Files;

public interface IUploadService
{
    Task<UploadServiceResult> CreateAsync(Guid actorUserId, UserRoleCode role, UploadCreateRequestDto request, string idempotencyKey, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<UploadServiceResult> CreateOfflineAsync(Guid actorUserId, UserRoleCode role, OfflineUploadCreateRequestDto request, string idempotencyKey, Guid? correlationId, CancellationToken cancellationToken = default)
        => Task.FromResult(new UploadServiceResult(UploadServiceStatus.InvalidInput));
    Task<UploadServiceStatus> CancelProjectUploadAsync(Guid actorUserId, UserRoleCode role, Guid uploadId, CancellationToken cancellationToken = default);
    Task<bool> IsOwnWebUploadAsync(Guid actorUserId, UserRoleCode role, Guid uploadId, CancellationToken cancellationToken = default);
    Task<UploadServiceResult> GetSessionAsync(Guid actorUserId, UserRoleCode role, Guid uploadId, CancellationToken cancellationToken = default);
    Task<UploadServiceResult> GetPartUrlsAsync(Guid actorUserId, UserRoleCode role, Guid uploadId, UploadPartUrlsRequestDto request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<UploadServiceResult> CompleteAsync(Guid actorUserId, UserRoleCode role, Guid uploadId, UploadCompleteRequestDto request, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<UploadServiceResult> CreateHandoverIntentAsync(Guid actor, UserRoleCode role, UploadCreateRequestDto request,
        string key, Guid? correlationId, CancellationToken token);
    Task<UploadServiceResult> GetFileMetadataAsync(Guid actorUserId, UserRoleCode role, Guid fileId, bool webSession = false, CancellationToken cancellationToken = default);
    Task<UploadServiceResult> DownloadAsync(Guid actorUserId, UserRoleCode role, Guid fileId, bool webSession = false, CancellationToken cancellationToken = default);
    Task ProcessOneVerificationAsync(CancellationToken cancellationToken = default);
    Task<UploadServiceResult> DownloadRangeAsync(Guid actor, UserRoleCode role, Guid fileId, long first, long last,
        string expectedVersion, bool webSession, CancellationToken token = default);
    Task<RoadGuardSystem.Repositories.Files.UploadPersistenceStatus> ProcessOneVerificationInRoundAsync(UploadVerificationRound round, CancellationToken cancellationToken = default);
}
