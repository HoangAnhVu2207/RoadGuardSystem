using RoadGuardSystem.BusinessObjects.Surveys;
namespace RoadGuardSystem.Repositories.Surveys;

public sealed record SurveyOccurrencePostponementCommand(Guid ActorId, Guid ProjectId, Guid SeriesPlanId, Guid OccurrenceId, DateTimeOffset PlannedAt, string Reason, string ExpectedVersion, string Key, string Fingerprint, Guid? CorrelationId);
public sealed record SurveyOccurrencePostponementResult(int Status, string? Code = null, SurveyV2OccurrenceView? Occurrence = null, SurveyScheduleError? ScheduleError = null);
