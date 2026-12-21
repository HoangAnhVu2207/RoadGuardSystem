namespace RoadGuardSystem.Repositories.Storage;

public interface IOfflineUploadPublicationStorage
{
    Task PublishVerifiedImageAsync(string attemptKey, string fileKey, CancellationToken cancellationToken = default);
}
