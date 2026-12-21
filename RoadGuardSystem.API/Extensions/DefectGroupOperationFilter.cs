using Microsoft.OpenApi.Models;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.API.Controllers;
using Swashbuckle.AspNetCore.SwaggerGen;
namespace RoadGuardSystem.API.Extensions;

public sealed class DefectGroupOperationFilter : IOperationFilter, ISchemaFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.MethodInfo.DeclaringType != typeof(DefectGroupsController)) return;
        var name = context.MethodInfo.Name;
        var post = context.ApiDescription.HttpMethod == "POST";
        var preview = name == nameof(DefectGroupsController.Preview);
        operation.OperationId = "fieldGroups" + name;
        operation.Summary = "Project defect grouping and atomic measurement batches: " + name;
        operation.Description = "Feature Features:DefectGroupsEnabled defaults false (404). Current PM commands; PM/Supervisor group/history reads. Crew may read only current-assigned batch items, including reassignment. Bearer or WebSession; cookie POST requires CSRF. No FastTrack permission, source verification or Reporter publication is granted by grouping. afterId/limit pages use SQL Guid order. Receipt replay rechecks current authority. Batch dispatch rechecks every FIELD source/geometry/assignee/version in one transaction; errors roll back tasks/outbox and batch. Preview reads/locks only and grants no execution permission. Progress comes from FIELD, with ENTIRE_BATCH or VISIBLE_TASKS denominator.";
        if (post)
        {
            if (!preview) Header(operation, "Idempotency-Key", "1..150 printable ASCII. Same actor/project/action/key and full route/body/If-Match fingerprint replays stored outcome; changed fingerprint conflicts.");
            if (name != "Create") Header(operation, "If-Match", "Strong quoted group version from latest group GET. 412 stale; replay uses the original version and same key.");
        }
        operation.Responses.Clear();
        var responseType = name switch
        {
            "List" => typeof(DefectGroupPageDto),
            "Batches" => typeof(MeasurementBatchPageDto),
            "History" or "BatchHistory" => typeof(DefectGroupHistoryPageDto),
            "Preview" => typeof(MeasurementPreviewDto),
            "Batch" or "Dispatch" => typeof(MeasurementBatchViewDto),
            _ => typeof(DefectGroupViewDto)
        };
        var schema = context.SchemaGenerator.GenerateSchema(responseType, context.SchemaRepository);
        foreach (var code in post && !preview ? new[] { "200", "201" } : new[] { "200" })
            operation.Responses[code] = new() { Description = code == "201" ? "Durably committed new command" : post && !preview ? "Authorized durable replay" : "Current scoped read", Content = new Dictionary<string, OpenApiMediaType> { ["application/json"] = new() { Schema = schema } }, Headers = new Dictionary<string, OpenApiHeader> { ["ETag"] = new() { Schema = new() { Type = "string" }, Description = "Quoted resource version (group for preview/group; immutable batch for batch response). Omitted for pages." }, ["Idempotency-Replayed"] = new() { Schema = new() { Type = "string", Enum = [new Microsoft.OpenApi.Any.OpenApiString("true"), new Microsoft.OpenApi.Any.OpenApiString("false")] } } } };
        foreach (var code in new[] { "400", "401", "403", "404", "409", "412", "422", "428" })
            operation.Responses[code] = new() { Description = code switch { "403" => "access_forbidden / CSRF failure", "404" => "not_found / feature_disabled", "409" => "idempotency_key_reused / member_already_present / parent_batch_mismatch / source_not_ready / field_task_already_open / group_closed / group_has_open_tasks / defect_not_group_member", "412" => "concurrency_conflict / defect_version_conflict", "428" => "precondition_required", "422" => "due_at_must_be_future", _ => "Authentication or request validation error" }, Content = new Dictionary<string, OpenApiMediaType> { ["application/problem+json"] = new() { Schema = context.SchemaGenerator.GenerateSchema(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), context.SchemaRepository) } } };
    }
    private static void Header(OpenApiOperation operation, string name, string description)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new()
        {
            Name = name,
            In = ParameterLocation.Header,
            Required = true,
            Description = description,
            Schema = new() { Type = "string" }
        });
    }
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        var required = context.Type.Name switch
        {
            nameof(DefectGroupCreateInput) => new[] { "displayName", "defects" },
            nameof(DefectGroupMembersInput) => new[] { "defects" },
            nameof(DefectGroupMemberInput) => new[] { "defectId", "defectVersion" },
            nameof(DefectGroupReasonInput) => new[] { "reason" },
            nameof(MeasurementBatchInput) => new[] { "assignedToUserId", "dueAt", "items" },
            nameof(MeasurementBatchPointInput) => new[] { "defectId", "defectVersion", "sourceKind", "routeVersionId", "purpose", "requiredMeasurementType", "measurementScope" },
            _ => null
        };
        if (required is null) return;
        schema.AdditionalPropertiesAllowed = false;
        schema.Required.UnionWith(required);
        foreach (var key in new[] { "items", "defects" })
            if (schema.Properties.TryGetValue(key, out var array)) { array.MinItems = 1; array.MaxItems = 100; }
        if (schema.Properties.TryGetValue("displayName", out var name)) { name.MinLength = 1; name.MaxLength = 200; }
        if (schema.Properties.TryGetValue("instructions", out var instructions)) instructions.MaxLength = 2000;
        if (schema.Properties.TryGetValue("requiredMeasurementType", out var type)) { type.Minimum = 1; type.Maximum = 6; }
    }

}
