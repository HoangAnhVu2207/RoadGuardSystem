using System.Text.Json.Serialization;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Repairs;
namespace RoadGuardSystem.Repositories.Inspections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPolicySetPublishInput(Guid OriginId, string Name, FieldPolicySetRule[] Rules,
    DateTimeOffset EffectiveFrom, DateTimeOffset EffectiveTo);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPolicySetRevokeInput(string Reason);
public sealed record FieldPolicySetView(Guid Id, Guid ProjectId, string Name, Guid PublishedBy,
    DateTimeOffset PublishedAt, DateTimeOffset EffectiveFrom, DateTimeOffset EffectiveTo,
    DateTimeOffset? RevokedAt, FieldPolicySetRule[] Rules, string Version);
public sealed record FieldPolicySetPage(FieldPolicySetView[] Items, Guid? NextAfterId, int Limit, DateTimeOffset AsOf);
public sealed record FieldPolicyPointRecordInput(Guid PointId, Guid AssignmentId, string SubjectKind);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPolicySubjectVersion(string Kind, Guid Id, string Version);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPolicyAssessmentFacts(string DefectTypeCode, DefectSeverity Severity,
    DateTimeOffset ObservedAt, RepairFieldPositionData LocationProof, RepairActualScopeData Scope,
    RepairFieldMeasurementData[] Measurements, Dictionary<string, bool?> StopConditions, string? ChecklistVersion = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPolicyNormalReferralInput(Guid OriginId, Guid AssessmentId, FieldPolicySubjectVersion SubjectVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPolicyMeasurementReviewInput(Guid OriginId, Guid MeasuredSubmissionId, string Decision,
    FieldPolicySubjectVersion SubjectVersion, string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointAssessmentRequest(Guid OriginId, FieldDiscoverySubmitInput? Source, FieldPointPhotoInput[] Photos,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FieldPolicyAssessmentFacts? PolicyFacts = null);
public sealed record FieldPolicyPointAssessmentInput(Guid OriginId, FieldPolicyAssessmentFacts Facts, FieldPointPhotoInput[] Photos);
public interface IFieldPolicyPointRepository
{
    Task<RepairWorkflowResult> PublishPolicySetAsync(Guid actor, UserRoleCode role, Guid project,
        FieldPolicySetPublishInput input, string key, CancellationToken token);
    Task<RepairWorkflowResult> ListPolicySetsAsync(Guid actor, UserRoleCode role, Guid project,
        string? state, string? search, Guid? afterId, int limit, CancellationToken token);
    Task<RepairWorkflowResult> ReadPolicySetAsync(Guid actor, UserRoleCode role, Guid project, Guid id, CancellationToken token);
    Task<RepairWorkflowResult> RevokePolicySetAsync(Guid actor, UserRoleCode role, Guid project, Guid id,
        string reason, string key, string version, CancellationToken token);
    Task<bool> IsPolicyPointAsync(Guid project, Guid point, CancellationToken token);
    Task<RepairWorkflowResult> RecordPolicyPointAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldPolicyPointRecordInput input, string key, string parentVersion, CancellationToken token);
    Task<RepairWorkflowResult> ReadPolicyPointAsync(Guid actor, UserRoleCode role, Guid project, Guid? point,
        Guid? parentTask, string? state, int limit, Guid? after, CancellationToken token);
    Task<RepairWorkflowResult> ExecutePolicyPointAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldPointCommand command, string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> SubmitPolicyPointSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldDiscoverySubmitInput input, string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> ReadPolicyPointHistoryAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        Guid? after, CancellationToken token);
}
