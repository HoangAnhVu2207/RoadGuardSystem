using System.ComponentModel.DataAnnotations;
namespace RoadGuardSystem.DTOs.Surveys;

public sealed record PostponeSurveyOccurrenceRequestDto(DateTimeOffset PlannedAt, [Required, MinLength(1), MaxLength(2000)] string Reason);
public sealed record SurveyOccurrencePostponementServiceResult(int Status, string? Code = null, SurveyPlanOccurrenceDto? Occurrence = null, RoadGuardSystem.BusinessObjects.Surveys.SurveyScheduleError? ScheduleError = null);
