using Microsoft.OpenApi.Models;
using RoadGuardSystem.API.Controllers;
using Swashbuckle.AspNetCore.SwaggerGen;
namespace RoadGuardSystem.API.Extensions;

public sealed class SurveyOccurrenceOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.MethodInfo.DeclaringType != typeof(SurveyV2Controller) || context.MethodInfo.Name != nameof(SurveyV2Controller.PostponeOccurrence)) return;
        operation.Description = "Project PM moves one unmaterialized BAND_V1 occurrence within its pinned warranty. If-Match uses occurrences[].version, not the plan version. Does not create a task or change other slots. Materialized slots use their plan postpone endpoint.";
        foreach (var parameter in operation.Parameters.Where(x => x.In == ParameterLocation.Header && x.Name is "If-Match" or "Idempotency-Key"))
        {
            parameter.Required = true;
            parameter.Description = parameter.Name == "If-Match" ? "Quoted Base64 rowversion from the selected occurrences[].version on GET plan." : "Persist for the intended request; replay with the same body and version.";
        }
        foreach (var (code, text) in new[] { ("400", "validation_error: malformed request."), ("401", "unauthorized: current session required."), ("403", "access_forbidden or csrf_failed: current PM project authority and Web CSRF required."),
            ("404", "not_found: series/occurrence scope mismatch."), ("409", "survey_occurrence_materialized, survey_scope_incompatible, survey_schedule_conflict or duplicate_request."), ("412", "concurrency_conflict: stale occurrence rowversion."),
            ("422", "survey_validation_failed, survey_time_range_invalid, survey_warranty_required, survey_warranty_selection_required or survey_outside_warranty."), ("428", "validation_error: Idempotency-Key and If-Match required.") })
            operation.Responses[code] = new OpenApiResponse { Description = text, Content = new Dictionary<string, OpenApiMediaType> { ["application/problem+json"] = new() { Schema = context.SchemaGenerator.GenerateSchema(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), context.SchemaRepository) } } };
        operation.Responses["200"].Description = "Updated occurrence or original successful replay; no other slot changed.";
        operation.Responses["200"].Headers["ETag"] = new OpenApiHeader { Description = "Selected occurrence rowversion, distinct from the plan version.", Schema = new OpenApiSchema { Type = "string" } };
    }
}
