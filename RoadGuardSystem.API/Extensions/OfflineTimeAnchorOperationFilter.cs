using Microsoft.OpenApi.Models;
using RoadGuardSystem.API.Controllers;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RoadGuardSystem.API.Extensions;

public sealed class OfflineTimeAnchorOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.MethodInfo.DeclaringType != typeof(OfflineWorkflowController) ||
            context.MethodInfo.Name is not (nameof(OfflineWorkflowController.IssueTimeAnchor) or nameof(OfflineWorkflowController.GetTimeAnchor))) return;
        var create = context.MethodInfo.Name == nameof(OfflineWorkflowController.IssueTimeAnchor);
        operation.Description = create
            ? "Current owner PM/Crew issues a device/project server observation. Idempotent replay retains the same anchor. No task authority or independently verified event time follows."
            : "Current owner reads an existing device/project anchor. Revoked devices cannot use it. GET does not create or renew an anchor.";
        if (create)
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "Idempotency-Key",
                In = ParameterLocation.Header,
                Required = true,
                Schema = new OpenApiSchema { Type = "string", MaxLength = 150 },
                Description = "Persist this key and the exact body before first send. Replay returns the same anchor; a new measurement exchange needs a new key."
            });
        foreach (var status in new[] { "400", "401", "403", "404", "409", "428" })
            operation.Responses[status] = new OpenApiResponse { Description = "ProblemDetails with code and correlationId; see OFFLINE-SERVER-TIME-ANCHORS handoff." };
    }
}
