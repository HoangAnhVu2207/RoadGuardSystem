using Microsoft.OpenApi.Models;
using Microsoft.OpenApi.Any;
using RoadGuardSystem.DTOs.Devices;
using Swashbuckle.AspNetCore.SwaggerGen;
using RoadGuardSystem.API.Controllers;

namespace RoadGuardSystem.API.Extensions;

public sealed class DroneRegistryOperationFilter : IOperationFilter, ISchemaFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.MethodInfo.DeclaringType != typeof(DronesController)) return;
        operation.Summary = "Supervisor manages the shared drone registry";
        operation.Description = "Supervisor only. Shared registry without project ownership. Reads require no CSRF; cookie writes require CSRF. Serial is immutable; metadata/status writes require a reason and replay key.";
        foreach (var p in operation.Parameters)
            if (p.Name is "Idempotency-Key" or "If-Match") p.Required = true;
        var codes = new Dictionary<string, string> { ["400"] = "validation_error: invalid input or cursor", ["401"] = "auth_unauthorized: login required", ["403"] = "access_forbidden or csrf_failed: current Supervisor authority required", ["404"] = "not_found: drone missing", ["409"] = "drone_serial_conflict, idempotency_key_reused or concurrency_conflict", ["428"] = "precondition_required: required mutation header missing" };
        if (context.MethodInfo.Name is nameof(DronesController.List) or nameof(DronesController.Detail)) { codes.Remove("409"); codes.Remove("428"); codes["403"] = "access_forbidden: current Supervisor authority required"; }
        if (context.MethodInfo.Name == nameof(DronesController.List)) codes.Remove("404");
        if (context.MethodInfo.Name == nameof(DronesController.Create)) codes["409"] = "drone_serial_conflict or idempotency_key_reused";
        if (context.MethodInfo.Name == nameof(DronesController.Update)) codes["409"] = "concurrency_conflict or idempotency_key_reused";
        foreach (var pair in codes)
            operation.Responses.TryAdd(pair.Key, new OpenApiResponse { Description = pair.Value, Content = new Dictionary<string, OpenApiMediaType> { ["application/problem+json"] = new() { Schema = context.SchemaGenerator.GenerateSchema(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), context.SchemaRepository) } } });
        foreach (var pair in operation.Responses)
        {
            pair.Value.Headers ??= new Dictionary<string, OpenApiHeader>();
            pair.Value.Headers.TryAdd("X-Correlation-ID", new OpenApiHeader { Description = "Request correlation ID", Schema = new() { Type = "string", Format = "uuid" } });
            if (pair.Key is "200" or "201" && context.MethodInfo.Name != nameof(DronesController.List))
                pair.Value.Headers.TryAdd("ETag", new OpenApiHeader { Description = "Quoted current drone version; use for If-Match", Schema = new() { Type = "string" } });
        }
    }
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type != typeof(DroneRegistryDto) && context.Type != typeof(CreateDroneDto) && context.Type != typeof(UpdateDroneDto)) return;
        if (context.Type == typeof(CreateDroneDto))
        {
            // MVC validates positional-record constructor parameters; publish the same required wire fields.
            schema.Required.UnionWith(new[] { "serialNo", "status", "reason" });
            schema.AdditionalPropertiesAllowed = false;
        }
        if (schema.Properties.TryGetValue("status", out var status))
        {
            status.Enum = new List<IOpenApiAny> { new OpenApiString("ACTIVE"), new OpenApiString("MAINTENANCE"), new OpenApiString("RETIRED") };
            status.Description = context.Type == typeof(UpdateDroneDto) ? "Omit to preserve status; explicit null is invalid." : "Existing drone registry status.";
        }
        if (schema.Properties.TryGetValue("version", out var version)) version.Description = "Durable audit generation and persisted state validator. Quote this value for If-Match; weak validators are rejected.";
        if (context.Type == typeof(UpdateDroneDto))
        {
            schema.AdditionalPropertiesAllowed = false;
            schema.Description = "Partial metadata update: omitted field unchanged; explicit null clears model/checklistVersion. At least one mutable field and reason required. Serial immutable.";
        }
    }
}
