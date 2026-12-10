using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using RoadGuardSystem.API.Controllers;
using RoadGuardSystem.Repositories.Repairs;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RoadGuardSystem.API.Extensions;

public sealed class RepairLateClaimOperationFilter : IOperationFilter, ISchemaFilter
{
    private static readonly string[] States = ["DRAFT", "PENDING_PM", "SUPPLEMENT_REQUIRED", "ACCEPTED_RESULT_ONLY", "REJECTED"];

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.MethodInfo.DeclaringType != typeof(RepairLateClaimsController)) return;
        var write = context.ApiDescription.HttpMethod == "POST";
        var versioned = context.MethodInfo.Name is nameof(RepairLateClaimsController.Submit) or nameof(RepairLateClaimsController.Decide);
        operation.Summary = "Late signed FastTrack declaration: separate result disposition";
        operation.Description = "Current Crew drafts/submits; current PM reviews. ACCEPT_RESULT records result only: no retroactive START, formal repair resolution or UTC verification. Cookie writes require CSRF. Retained signed sources are revalidated.";
        foreach (var parameter in operation.Parameters)
        {
            if (parameter.Name == "limit") { parameter.Schema.Minimum = 1; parameter.Schema.Maximum = 100; }
            if (parameter.Name == "state") parameter.Schema.Enum = States.Select(x => (IOpenApiAny)new OpenApiString(x)).ToList();
        }
        if (write)
        {
            operation.Parameters.Add(new()
            {
                Name = "Idempotency-Key",
                In = ParameterLocation.Header,
                Required = true,
                Schema = new() { Type = "string", MaxLength = 150 },
                Description = "Current-authority guarded exact replay; different command conflicts."
            });
            if (versioned) operation.Parameters.Add(new()
            {
                Name = "If-Match",
                In = ParameterLocation.Header,
                Required = true,
                Schema = new() { Type = "string" },
                Description = "Strong quoted claim version from GET, not RepairItem version; weak validators rejected."
            });
            operation.Responses.TryAdd("200", new()
            {
                Description = "Exact idempotent replay",
                Content = new Dictionary<string, OpenApiMediaType>
                { ["application/json"] = new() { Schema = context.SchemaGenerator.GenerateSchema(typeof(RepairLateClaimView), context.SchemaRepository) } }
            });
        }
        var errors = new Dictionary<string, string>
        {
            ["400"] = "validation_error",
            ["401"] = "unauthorized",
            ["403"] = "access_forbidden, csrf_failed, current_review_assignee_required, repair_binding_not_current or repair_assignment_not_current",
            ["404"] = "not_found"
        };
        if (write)
        {
            errors["409"] = "late_claim_exists, late_claim_binding_not_current, late_claim_source_invalid, late_claim_sources_incomplete, late_claim_evidence_source_mismatch, late_claim_evidence_time_conflict, evidence_pending, evidence_version_mismatch, invalid_state_transition, project_not_active, field_observation_online_start_required, concurrency_conflict or idempotency_key_reused";
            errors["428"] = "precondition_required";
        }
        foreach (var pair in errors) operation.Responses.TryAdd(pair.Key, new()
        {
            Description = pair.Value,
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/problem+json"] = new()
                { Schema = context.SchemaGenerator.GenerateSchema(typeof(ProblemDetails), context.SchemaRepository) }
            }
        });
        foreach (var pair in operation.Responses)
        {
            pair.Value.Headers.TryAdd("X-Correlation-ID", new() { Schema = new() { Type = "string" } });
            if (pair.Key is "200" or "201" && context.MethodInfo.Name != nameof(RepairLateClaimsController.List))
                pair.Value.Headers.TryAdd("ETag", new() { Schema = new() { Type = "string" }, Description = "Strong quoted claim version" });
            if (pair.Key == "201") pair.Value.Headers.TryAdd("Location", new() { Schema = new() { Type = "string" }, Description = "Scoped claim detail URL" });
            if (pair.Key == "200" && write) pair.Value.Headers.TryAdd("Idempotency-Replayed", new() { Schema = new() { Type = "string" }, Description = "true for exact receipt replay" });
        }
    }

    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        if (!context.Type.Name.StartsWith("RepairLateClaim", StringComparison.Ordinal)) return;
        if (context.Type == typeof(RepairLateClaimCreateInput) || context.Type == typeof(RepairLateClaimSubmitInput) ||
            context.Type == typeof(RepairLateClaimDecisionInput) || context.Type == typeof(RepairLateClaimEvidenceInput))
            schema.AdditionalPropertiesAllowed = false;
        foreach (var name in new[] { "explanation", "reason" })
            if (schema.Properties.TryGetValue(name, out var text)) { text.MinLength = 1; text.MaxLength = 2000; }
        if (context.Type == typeof(RepairLateClaimSubmitInput) && schema.Properties.TryGetValue("evidence", out var files))
        {
            files.MaxItems = 100;
            files.Description = "P0 accepts up to 30 files. P1 accepts up to 100 files and requires the AFTER evidence declared in the retained signed batch for result acceptance.";
        }
        foreach (var name in new[] { "originalTimeVerified", "executionAuthorizationCreated", "formalRepairResolved" })
            if (schema.Properties.TryGetValue(name, out var flag)) { flag.ReadOnly = true; flag.Enum = [new OpenApiBoolean(false)]; }
        if (schema.Properties.TryGetValue("decision", out var decision))
            decision.Enum = [new OpenApiString("ACCEPT_RESULT"), new OpenApiString("REQUEST_SUPPLEMENT"), new OpenApiString("REJECT")];
        if (schema.Properties.TryGetValue("state", out var state)) state.Enum = States
            .Select(x => (IOpenApiAny)new OpenApiString(x)).ToList();
    }
}
