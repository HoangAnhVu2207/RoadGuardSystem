using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Surveys;

public interface ISurveyV2Repository
{
    Task<SurveyOccurrencePostponementResult> PostponeOccurrenceAsync(SurveyOccurrencePostponementCommand command, CancellationToken token = default) => Task.FromResult(new SurveyOccurrencePostponementResult(404, "not_found"));
    Task<SurveyV2PlanPersistenceResult> CompletePlanAsync(SurveyPlanCompletionRequest request, CancellationToken token = default) => Task.FromResult(new SurveyV2PlanPersistenceResult(SurveyV2PersistenceStatus.Conflict));
    Task<IReadOnlyList<EligibleDroneRecord>> ListActiveDronesAsync(Guid? afterId, int take, CancellationToken cancellationToken = default);
    Task<SurveyV2PlanPersistenceResult> CreatePlanAsync(SurveyV2PlanCreationRequest request, CancellationToken cancellationToken = default);
    Task<SurveyV2PlanPersistenceResult> PostponePlanAsync(SurveyV2PlanPostponementRequest request, CancellationToken cancellationToken = default);
    Task<SurveyV2TaskPersistenceResult> CreateTaskAsync(SurveyV2TaskCreationRequest request, CancellationToken cancellationToken = default);
    Task<SurveyV2TaskPersistenceView?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken = default);
    Task<SurveyV2TaskPagePersistenceResult> ListMyTasksAsync(Guid operatorUserId, string? cursor, int limit, RoadGuardSystem.Repositories.Mobile.MobileTaskListFilter? filter = null, CancellationToken cancellationToken = default);
    Task<SurveyV2TaskPersistenceResult> MutateTaskAsync(SurveyV2TaskMutationRequest request, CancellationToken cancellationToken = default);
    Task<Guid?> GetPlanProjectIdAsync(Guid planId, CancellationToken cancellationToken = default);
    Task<SurveyDatasetPersistenceResult> SubmitDatasetAsync(SurveyDatasetSubmissionRequest request, CancellationToken cancellationToken = default);
    Task<Guid?> GetTaskProjectIdAsync(Guid taskId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SurveyDatasetListRecord>> ListTaskDatasetsAsync(Guid taskId, Guid projectId,
        DateTimeOffset? afterSubmittedAt, Guid? afterId, int take, CancellationToken cancellationToken = default);
    Task<SurveyDatasetAccessView?> GetDatasetAccessAsync(Guid datasetId, CancellationToken cancellationToken = default);
    Task<SurveyV2PlanPersistenceView?> ReadPlanAsync(Guid id, CancellationToken token = default) => Task.FromResult<SurveyV2PlanPersistenceView?>(null);
    Task<DatasetDetailRecord?> ReadDatasetAsync(Guid id, CancellationToken token = default) => Task.FromResult<DatasetDetailRecord?>(null);
}
