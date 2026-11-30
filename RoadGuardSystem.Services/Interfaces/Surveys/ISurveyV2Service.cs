using RoadGuardSystem.DTOs.Surveys;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Services.Surveys;

public interface ISurveyV2Service
{
    Task<SurveyOccurrencePostponementServiceResult> PostponeOccurrenceAsync(Guid actor, UserRoleCode role, Guid planId, Guid occurrenceId, PostponeSurveyOccurrenceRequestDto input, string key, string expectedVersion, Guid? correlationId, CancellationToken token = default) => Task.FromResult(new SurveyOccurrencePostponementServiceResult(404, "not_found"));
    Task<SurveyV2ServiceResult> CompletePlanAsync(Guid actor, UserRoleCode role, Guid planId, CompleteSurveyPlanRequestDto request, string key, string expectedVersion, CancellationToken token = default);
    Task<(SurveyV2ServiceStatus Status, IReadOnlyList<EligibleDroneDto> Items)> ListEligibleDronesAsync(
        Guid actor, UserRoleCode role, Guid taskId, Guid? afterId, int take, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> CreatePlanAsync(Guid actorUserId, UserRoleCode role, Guid projectId, CreateSurveyPlanV2RequestDto request, string idempotencyKey, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> PostponePlanAsync(Guid actorUserId, UserRoleCode role, Guid planId, PostponeSurveyPlanV2RequestDto request, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> CreateTaskAsync(Guid actorUserId, UserRoleCode role, Guid projectId, CreateSurveyTaskV2RequestDto request, string idempotencyKey, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> GetTaskAsync(Guid actorUserId, UserRoleCode role, Guid taskId, CancellationToken cancellationToken = default);
    Task<SurveyTaskPageV2ResponseDto?> ListMyTasksAsync(Guid actorUserId, UserRoleCode role, string? cursor, int? limit, RoadGuardSystem.Repositories.Mobile.MobileTaskListFilter? filter = null, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> CompleteTaskAsync(Guid actorUserId, UserRoleCode role, Guid taskId, CompleteSurveyTaskRequestDto request, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> AcceptTaskAsync(Guid actorUserId, UserRoleCode role, Guid taskId, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> DeclineTaskAsync(Guid actorUserId, UserRoleCode role, Guid taskId, SurveyTaskReasonV2RequestDto request, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> CancelTaskAsync(Guid actorUserId, UserRoleCode role, Guid taskId, SurveyTaskReasonV2RequestDto request, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> ReassignTaskAsync(Guid actorUserId, UserRoleCode role, Guid taskId, ReassignSurveyTaskV2RequestDto request, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> RequestSupplementAsync(Guid actorUserId, UserRoleCode role, Guid taskId, SupplementSurveyTaskV2RequestDto request, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<SurveyV2ServiceResult> SubmitDatasetAsync(Guid actorUserId, UserRoleCode role, Guid taskId, SubmitDatasetRequestDto request, string idempotencyKey, string expectedVersion, Guid? correlationId, CancellationToken cancellationToken = default);
    Task<(SurveyV2ServiceStatus Status, IReadOnlyList<DatasetListItemDto> Items)> ListTaskDatasetsAsync(
        Guid actor, UserRoleCode role, Guid taskId, DateTimeOffset? afterSubmittedAt, Guid? afterId, int take,
        CancellationToken cancellationToken = default);
    Task<DatasetCoverageServiceResult> GetDatasetCoverageAsync(Guid actorUserId, UserRoleCode role, Guid datasetId, CancellationToken cancellationToken = default);
    Task<(SurveyV2ServiceStatus Status, object? Value, string? Version)> ReadResourceAsync(Guid actor, UserRoleCode role, Guid id, string resource, CancellationToken token = default)
        => Task.FromResult<(SurveyV2ServiceStatus, object?, string?)>((SurveyV2ServiceStatus.NotFound, null, null));
}
