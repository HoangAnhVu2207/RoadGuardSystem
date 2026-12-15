using System.Text.Json.Serialization;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.DTOs.Repairs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProjectFastTrackPolicyDraftRequest(
    [property: JsonRequired] Guid? BaseRevisionId,
    [property: JsonRequired] IReadOnlyList<ProjectFastTrackPolicyRule> Rules,
    [property: JsonRequired] IReadOnlyList<ProjectFastTrackPolicyMethod> Methods,
    DateTimeOffset? ValidUntil = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProjectFastTrackPolicyPublishRequest(
    [property: JsonRequired] Guid? BaseRevisionId,
    [property: JsonRequired] string Reason);
