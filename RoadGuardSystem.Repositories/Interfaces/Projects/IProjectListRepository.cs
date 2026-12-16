using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.DirectoryQueries;

namespace RoadGuardSystem.Repositories.Projects;

public sealed record ProjectListPersistenceItem(
    Guid ProjectId,
    string ProjectCode,
    string Name,
    ProjectStatus Status,
    Guid? PrimaryProjectManagerUserId,
    string? PrimaryProjectManagerName,
    DateTimeOffset CreatedAt);

public interface IProjectListRepository
{
    Task<IReadOnlyList<ProjectListPersistenceItem>> ListAsync(
        Guid actorUserId, UserRoleCode actorRole, DateOnly effectiveOn,
        string? search, ProjectStatus? status, DateTimeOffset? afterCreatedAt,
        Guid? afterId, int limit, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProjectListPersistenceItem>> ListByNameAsync(Guid actorUserId, UserRoleCode actorRole, DateOnly effectiveOn,
        string? search, ProjectStatus? status, DirectoryNamePosition? after, int limit, CancellationToken cancellationToken);
}
