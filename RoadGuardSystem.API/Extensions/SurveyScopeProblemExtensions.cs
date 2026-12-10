using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.BusinessObjects.Surveys;

namespace RoadGuardSystem.API.Extensions;

internal static class SurveyScopeProblemExtensions
{
    public static (int Status, string Title) ToHttpStatus(this SurveyScopeProblem problem) => problem.Code switch
    {
        "survey_scope_length_exceeded" => (422, "Survey scope exceeds the maximum length"),
        "survey_scope_overlap" => (409, "Survey scope overlaps an open survey"),
        "survey_scope_comparison_required" => (409, "An open survey scope cannot be compared"),
        "survey_scope_busy" => (503, "Survey scope is busy. Retry the request."),
        _ => (409, "Source scope is invalid")
    };

    public static void AddSurveyScopeDetails(this ProblemDetails details, SurveyScopeProblem problem)
    {
        Add("existingPlanId", problem.ExistingPlanId);
        Add("existingTaskId", problem.ExistingTaskId);
        Add("existingPlanStatus", problem.ExistingPlanStatus);
        Add("conflicts", problem.Conflicts);
        Add("selectedLengthMeters", problem.SelectedLengthMeters);
        Add("maxLengthMeters", problem.MaxLengthMeters);
        Add("planId", problem.PlanId);
        Add("occurrenceId", problem.OccurrenceId);
        Add("taskId", problem.TaskId);
        Add("scope", problem.Scope);

        void Add(string key, object? value)
        {
            if (value is not null) details.Extensions[key] = value;
        }
    }
}
