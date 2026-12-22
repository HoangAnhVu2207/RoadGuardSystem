using Microsoft.OpenApi.Models;
using RoadGuardSystem.API.Files;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RoadGuardSystem.API.Extensions;

public sealed class EvidencePreviewOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.MethodInfo.IsDefined(typeof(ImagePreviewAttribute), false)) return;
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "imagePreview",
            In = ParameterLocation.Query,
            Description = "Set 640 for a private WebP preview of eligible JPEG/PNG evidence. Omit for original bytes.",
            Schema = new OpenApiSchema { Type = "string", Pattern = "^640$" }
        });
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "sourceVersion",
            In = ParameterLocation.Query,
            Description = "Optional preview pin. Case and files use file version. FIELD and repair use source checksum.",
            Schema = new OpenApiSchema { Type = "string" }
        });
        operation.Responses["200"].Content["image/webp"] = new OpenApiMediaType
        { Schema = new OpenApiSchema { Type = "string", Format = "binary" } };
        operation.Responses.TryAdd("400", new OpenApiResponse { Description = "Invalid preview profile" });
        operation.Responses.TryAdd("412", new OpenApiResponse { Description = "Source pin mismatch" });
        operation.Responses.TryAdd("503", new OpenApiResponse { Description = "Preview unavailable" });
        foreach (var response in operation.Responses.Values)
            response.Headers.TryAdd("X-Correlation-ID", new OpenApiHeader
            { Description = "Request correlation UUID", Schema = new() { Type = "string", Format = "uuid" } });
    }
}
