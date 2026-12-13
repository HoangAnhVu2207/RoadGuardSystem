using RoadGuardSystem.BusinessObjects.Surveys;

namespace RoadGuardSystem.Repositories.Surveys;

public sealed record SurveyV2TaskPersistenceResult(SurveyV2PersistenceStatus Status, SurveyV2TaskPersistenceView? Task = null, SurveyScheduleError? ScheduleError = null, string? ReasonCode = null, SurveyScopeProblem? ScopeProblem = null);
