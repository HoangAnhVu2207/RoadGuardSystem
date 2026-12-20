using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using System.Text.Json;
using RoadGuardSystem.ApiTests.Infrastructure;
using Xunit;
namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class DefectGroupHttpTests
{
    [Fact]
    public async Task SwaggerPublishesGroupBatchSecurityPreconditionsAndReplayContract()
    {
        await using var factory = new CustomWebApplicationFactory("Development");
        await using var cleanHost = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddControllers().ConfigureApplicationPartManager(parts =>
            {
                foreach (var part in parts.ApplicationParts.OfType<AssemblyPart>().Where(x => x.Assembly == typeof(DefectGroupHttpTests).Assembly).ToArray())
                    parts.ApplicationParts.Remove(part);
            })));
        using var client = cleanHost.CreateClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);
        Assert.DoesNotContain(document.RootElement.GetProperty("paths").EnumerateObject(), x => x.Name.StartsWith("/api/v1/Probe", StringComparison.Ordinal));
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(source.FullName, "RoadGuardSystem.slnx"))) source = source.Parent!;
        using var pinned = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(source.FullName, "deploy", "fe-handoff", "openapi.json")));
        var operations = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(p => p.Value.EnumerateObject().Select(m => (p.Name, Method: m.Name, Value: m.Value)))
            .Where(x => x.Value.TryGetProperty("operationId", out var id) && id.GetString()!.StartsWith("fieldGroups", StringComparison.Ordinal)).ToArray();
        Assert.Equal(12, operations.Length);
        foreach (var operation in operations)
        {
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
                System.Text.Json.Nodes.JsonNode.Parse(operation.Value.GetRawText()),
                System.Text.Json.Nodes.JsonNode.Parse(pinned.RootElement.GetProperty("paths").GetProperty(operation.Name).GetProperty(operation.Method).GetRawText())));
            Assert.Contains(operation.Value.GetProperty("security").EnumerateArray(), x => x.TryGetProperty("Bearer", out _));
            Assert.Contains(operation.Value.GetProperty("security").EnumerateArray(), x => x.TryGetProperty("WebSession", out _) &&
                (operation.Method != "post" || x.TryGetProperty("CsrfToken", out _)));
            Assert.True(operation.Value.GetProperty("responses").TryGetProperty("404", out _));
            if (operation.Method != "post") continue;
            var parameters = operation.Value.GetProperty("parameters").EnumerateArray().ToArray();
            var preview = operation.Name.EndsWith("/preview", StringComparison.Ordinal);
            Assert.Equal(!preview, parameters.Any(x => x.GetProperty("name").GetString() == "Idempotency-Key" && x.GetProperty("required").GetBoolean()));
            var create = operation.Name.EndsWith("/defect-groups", StringComparison.Ordinal);
            Assert.Equal(!create, parameters.Any(x => x.GetProperty("name").GetString() == "If-Match" && x.GetProperty("required").GetBoolean()));
        }
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.GetProperty("MeasurementBatchViewDto").GetProperty("properties").TryGetProperty("progress", out _));
        Assert.True(schemas.GetProperty("DefectGroupViewDto").GetProperty("properties").TryGetProperty("workflowLinks", out _));
        Assert.False(schemas.GetProperty("MeasurementBatchInput").GetProperty("additionalProperties").GetBoolean());
        if (Environment.GetEnvironmentVariable("RG_GROUP_SWAGGER") is { } path) await File.WriteAllTextAsync(path, json);
    }
}
