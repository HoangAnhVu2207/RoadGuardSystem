using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Repairs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProjectFastTrackPolicyRule(
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Mode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MaxOpeningMmExclusive = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? CheckIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MethodRef = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonNumberHandling(JsonNumberHandling.Strict)] int? MaxLengthMm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonNumberHandling(JsonNumberHandling.Strict)] int? MaxWidthMm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonNumberHandling(JsonNumberHandling.Strict)] int? MaxDepthMm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MaxVolumeM3 = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProjectFastTrackPolicyMethod([property: JsonRequired] string Ref, [property: JsonRequired] string Text);

public sealed record ProjectFastTrackPolicyDefinition(Guid? BaseRevisionId, IReadOnlyList<ProjectFastTrackPolicyRule> Rules,
    IReadOnlyList<ProjectFastTrackPolicyMethod> Methods, DateTimeOffset? ValidUntil);

public sealed record ProjectFastTrackPolicyRevision(Guid RevisionId, int RevisionNo, DateTimeOffset EffectiveAt,
    IReadOnlyList<ProjectFastTrackPolicyRule> Rules, IReadOnlyList<ProjectFastTrackPolicyMethod> Methods, DateTimeOffset? ValidUntil);

public sealed record ProjectFastTrackMeasurements(int? LengthMm = null, int? WidthMm = null, int? DepthMm = null,
    string? LengthM = null, string? MaxOpeningMm = null, string? VolumeM3 = null, IReadOnlyDictionary<string, bool?>? Checklist = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AreaM2 = null);

public sealed record ProjectFastTrackEvaluation(bool Eligible, string Reason, string? VolumeM3 = null);
