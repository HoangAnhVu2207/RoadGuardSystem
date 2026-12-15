using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Repairs;

public enum ProjectFastTrackPolicyAction { Current, CreateDraft, ReadDraft, Publish, ReadRevision }

public sealed record ProjectFastTrackPolicyCommand(
    Guid ActorId, UserRoleCode Role, Guid ProjectId, ProjectFastTrackPolicyAction Action,
    Guid? ResourceId = null, ProjectFastTrackPolicyDefinition? Draft = null,
    ProjectFastTrackPolicyPublication? Publication = null, string? Key = null, string? IfMatch = null);

public sealed record ProjectFastTrackPolicyResult(int Status, string? Code = null, object? Value = null, string? Version = null);

public sealed record ProjectFastTrackPolicyPublication(Guid? BaseRevisionId, string Reason);

public sealed record ProjectFastTrackPolicyCurrent(Guid ProjectId, bool Ready, IReadOnlyList<string> MissingCodes,
    ProjectFastTrackPolicyRevision? Current, string Version, Guid? LatestDraftId, Guid? HeadRevisionId, bool EditLocked, string? LockReason);

public sealed record ProjectFastTrackPolicyDraftCreated(Guid DraftId, string Version, IReadOnlyList<string> MissingCodes);

public sealed record ProjectFastTrackPolicyDraft(Guid DraftId, Guid? BaseRevisionId, IReadOnlyList<ProjectFastTrackPolicyRule> Rules,
    IReadOnlyList<ProjectFastTrackPolicyMethod> Methods, string Version, DateTimeOffset? ValidUntil);

public sealed record ProjectFastTrackPolicyPublished(Guid RevisionId, int RevisionNo, DateTimeOffset EffectiveAt, string Version);
