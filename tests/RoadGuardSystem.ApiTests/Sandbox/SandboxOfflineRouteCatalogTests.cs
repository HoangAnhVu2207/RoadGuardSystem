using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using RoadGuardSystem.API.Controllers;
using RoadGuardSystem.API.Extensions;
using Xunit;

namespace RoadGuardSystem.ApiTests.Sandbox;

// Reflection only: no collection fixture, WebApplicationFactory, Program startup or network.
public sealed class SandboxOfflineRouteCatalogTests
{
    [Fact]
    public void LedgerExactlyMatchesCurrentControllerMethodRoutes()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AGENTS.md"))) root = root.Parent;
        Assert.NotNull(root);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "deploy", "fe-handoff", "FE-API-CATALOG.json")));
        var expected = json.RootElement.GetProperty("operations").EnumerateArray().Select(row =>
            (row.GetProperty("method").GetString()!.ToUpperInvariant(), row.GetProperty("path").GetString()!)).ToHashSet();
        var actual = new HashSet<(string, string)>();
        // HandoffBootstrap conditionally maps this operational minimal endpoint.
        var bootstrap = File.ReadAllText(Path.Combine(root.FullName, "RoadGuardSystem.API", "Extensions", "HandoffBootstrap.cs"));
        Assert.Contains("app.MapGet(\"/ready\"", bootstrap);
        Assert.NotNull(typeof(HandoffBootstrap).GetMethod(nameof(HandoffBootstrap.MapReadiness)));
        actual.Add(("GET", "/ready"));
        foreach (var controller in typeof(ProjectsController).Assembly.GetTypes()
                     .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t)))
            foreach (var action in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                foreach (var verb in action.GetCustomAttributes<HttpMethodAttribute>())
                    foreach (var prefix in controller.GetCustomAttributes<RouteAttribute>().Select(a => a.Template).DefaultIfEmpty(""))
                        foreach (var method in verb.HttpMethods)
                        {
                            var template = verb.Template ?? "";
                            var combined = template.StartsWith('/') || template.StartsWith("~/", StringComparison.Ordinal)
                                ? template.TrimStart('~', '/') : prefix.TrimEnd('/') + "/" + template;
                            var route = "/" + combined.Trim('/').Replace("v{version:apiVersion}", "v1", StringComparison.Ordinal);
                            route = Regex.Replace(route, @"\{(\w+):[^}]+\}", "{$1}");
                            if (route.StartsWith("/api/v1/", StringComparison.Ordinal))
                                Assert.True(actual.Add((method, route)), $"Duplicate route: {method} {route} ({controller.Name}.{action.Name})");
                        }
        Assert.Equal(264, expected.Count);
        // The historical 260-operation snapshot now also contains the four routing-map operations.
        foreach (var route in new[]
        {
            ("GET", "/api/v1/company/road-map"),
            ("GET", "/api/v1/cases/{caseId}/routing-candidates"),
            ("GET", "/api/v1/cases/{caseId}/routing-decisions"),
            ("POST", "/api/v1/cases/{caseId}/routing-decisions")
        }) Assert.Contains(route, expected);
        // Source-verified additions below remain outside the historical snapshot.
        var additions = new HashSet<(string, string)>
        {
            // RC4 Web and Mobile routes, including the project route list.
            ("GET", "/api/v1/cases/{caseId}/reports/{reportId}/files/{fileId}"),
            ("GET", "/api/v1/cases/{caseId}/reports/{reportId}/files/{fileId}/content"),
            ("POST", "/api/v1/cases/{caseId}/route"),
            ("GET", "/api/v1/cases/{caseId}/routing"),
            ("POST", "/api/v1/cases/{caseId}/supplement-requests"),
            ("GET", "/api/v1/cases/{caseId}/verification"),
            ("GET", "/api/v1/me/crew-tasks"),
            ("GET", "/api/v1/me/drone-missions"),
            ("GET", "/api/v1/me/reports/{reportId}/progress"),
            ("GET", "/api/v1/notifications/operations"),
            ("GET", "/api/v1/operations/routing-inbox"),
            ("GET", "/api/v1/projects/operations/priorities"),
            ("GET", "/api/v1/projects/operations/schedule"),
            ("GET", "/api/v1/projects/operations/defect-pins"),
            ("GET", "/api/v1/projects/operations/route-geometries"),
            ("GET", "/api/v1/projects/operations/summary"),
            ("GET", "/api/v1/projects/{projectId}/ai-candidates"),
            ("POST", "/api/v1/projects/{projectId}/ai-candidates/{candidateId}/decision"),
            ("GET", "/api/v1/projects/{projectId}/assignees"),
            ("GET", "/api/v1/projects/{projectId}/crew-tasks"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks"),
            ("GET", "/api/v1/projects/{projectId}/crew-tasks/{taskId}"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/accept"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/assign"),
            ("GET", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/bundle"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/capture-admissions"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/complete"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/deadline"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/decline"),
            ("GET", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/evidence/{fileId}"),
            ("GET", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/evidence/{fileId}/content"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/incidents"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/incidents/{incidentId}/conclude"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/incidents/{incidentId}/request-verification"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/incidents/{incidentId}/submit-verification"),
            ("GET", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/progress"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/reassign"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/result-batches"),
            ("POST", "/api/v1/projects/{projectId}/crew-tasks/{taskId}/submit-normal"),
            ("GET", "/api/v1/projects/{projectId}/defects/worklist"),
            ("GET", "/api/v1/projects/{projectId}/drone-missions"),
            ("POST", "/api/v1/projects/{projectId}/drone-missions"),
            ("GET", "/api/v1/projects/{projectId}/drone-missions/{missionId}"),
            ("GET", "/api/v1/projects/{projectId}/drone-missions/{missionId}/coverage"),
            ("GET", "/api/v1/projects/{projectId}/drone-missions/{missionId}/eligible-drones"),
            ("POST", "/api/v1/projects/{projectId}/drone-missions/{missionId}/legs/{legId}/clips"),
            ("POST", "/api/v1/projects/{projectId}/drone-missions/{missionId}/response"),
            ("POST", "/api/v1/projects/{projectId}/drone-missions/{missionId}/strip-confirmations"),
            ("POST", "/api/v1/projects/{projectId}/drone-missions/{missionId}/supplements"),
            ("GET", "/api/v1/projects/{projectId}/evidence/{fileId}"),
            ("GET", "/api/v1/projects/{projectId}/evidence/{fileId}/content"),
            ("GET", "/api/v1/projects/{projectId}/fast-track-policies/current"),
            ("POST", "/api/v1/projects/{projectId}/fast-track-policies/drafts"),
            ("GET", "/api/v1/projects/{projectId}/fast-track-policies/drafts/{draftId}"),
            ("POST", "/api/v1/projects/{projectId}/fast-track-policies/drafts/{draftId}/publish"),
            ("GET", "/api/v1/projects/{projectId}/fast-track-policies/revisions/{revisionId}"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/submissions"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/submissions"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/attempts/{attemptId}/review"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/decision"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/dispatch"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/execution"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/final-confirmation"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/recurrences"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/withdraw"),
            ("GET", "/api/v1/projects/{projectId}/results"),
            ("POST", "/api/v1/projects/{projectId}/results/{resultId}/review"),
            ("GET", "/api/v1/projects/{projectId}/operations/ai-candidates"),
            ("GET", "/api/v1/projects/{projectId}/operations/defects"),
            ("GET", "/api/v1/projects/{projectId}/operations/drone-missions"),
            ("GET", "/api/v1/projects/{projectId}/operations/members"),
            ("GET", "/api/v1/projects/{projectId}/operations/packages"),
            ("GET", "/api/v1/projects/{projectId}/operations/priorities"),
            ("GET", "/api/v1/projects/{projectId}/operations/results"),
            ("GET", "/api/v1/projects/{projectId}/operations/routes"),
            ("GET", "/api/v1/projects/{projectId}/operations/schedule"),
            ("GET", "/api/v1/projects/{projectId}/operations/tasks"),
            ("GET", "/api/v1/projects/{projectId}/operations/verification-inbox"),
            ("GET", "/api/v1/projects/{projectId}/route-candidates"),
            ("GET", "/api/v1/projects/{projectId}/routes"),
            ("POST", "/api/v1/projects/{projectId}/routes"),
            ("GET", "/api/v1/projects/{projectId}/routes/{routeId}"),
            ("PUT", "/api/v1/projects/{projectId}/routes/{routeId}"),
            ("GET", "/api/v1/projects/{projectId}/routes/{routeId}/density"),
            ("POST", "/api/v1/projects/{projectId}/routes/{routeId}/source-decisions"),
            ("GET", "/api/v1/projects/{projectId}/validation-runs"),
            ("GET", "/api/v1/projects/{projectId}/verification-inbox"),
            ("GET", "/api/v1/routing-inbox"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/late-claims"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/late-claims"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/late-claims/{claimId}"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/late-claims/{claimId}/submissions"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/late-claims/{claimId}/decisions"),
            ("POST", "/api/v1/projects/{projectId}/offline/time-anchors"),
            ("GET", "/api/v1/projects/{projectId}/offline/time-anchors/{anchorId}"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/eligibility"),
            ("GET", "/api/v1/projects/{projectId}/reports/{reportId}/possible-matches"),
            ("GET", "/api/v1/projects/{projectId}/reports/{reportId}/matching-location"),
            ("POST", "/api/v1/projects/{projectId}/reports/{reportId}/matching-location"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-evidence/{evidenceId}/content"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-tasks/{taskId}/geometry"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-tasks/{taskId}/history"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-tasks/{taskId}/submissions/{submissionId}"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-tasks/{taskId}/evidence/{fileId}"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-tasks/{taskId}/evidence/{fileId}/content"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/temporary-safety-obligations"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/temporary-safety-obligations"),
            ("GET", "/api/v1/projects/overviews"),
            ("GET", "/api/v1/projects/{projectId}/member-contacts"),
            ("GET", "/api/v1/projects/{projectId}/task-assignees"),
            ("GET", "/api/v1/projects/{projectId}/repair-policies"),
            ("GET", "/api/v1/users/{userId}/organization"),
            ("PUT", "/api/v1/users/{userId}/organization"),
            ("PUT", "/api/v1/projects/{projectId}/locality"),
            ("POST", "/api/v1/notifications/read-batch"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/planning"),
            ("PUT", "/api/v1/projects/{projectId}/repair-packages/{packageId}/planning"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/planning"),
            ("PUT", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/planning"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-defect"),
            ("GET", "/api/v1/catalog/defect-types"),
            ("GET", "/api/v1/drones"),
            ("GET", "/api/v1/drones/{droneId}"),
            ("POST", "/api/v1/drones"),
            ("PATCH", "/api/v1/drones/{droneId}"),
            ("GET", "/api/v1/catalog/defect-types/admin"),
            ("POST", "/api/v1/catalog/defect-types/admin"),
            ("PUT", "/api/v1/catalog/defect-types/admin/{code}"),
            ("GET", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/safety-measures"),
            ("POST", "/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/safety-measures/{measureId}/resolution"),
            ("POST", "/api/v1/invitations/preview"),
            ("GET", "/api/v1/projects/{projectId}/members/eligible"),
            ("POST", "/api/v1/projects/{projectId}/members"),
            ("PATCH", "/api/v1/users/{userId}/phone-number"),
            ("GET", "/api/v1/me/phone-number"),
            ("PATCH", "/api/v1/me/phone-number"),
            ("POST", "/api/v1/survey-plans/{planId}/complete"),
            ("POST", "/api/v1/survey-plans/{planId}/occurrences/{occurrenceId}/postpone"),
            ("POST", "/api/v1/survey-tasks/{taskId}/complete"),
            ("GET", "/api/v1/survey-tasks/{taskId}/datasets"),
            ("POST", "/api/v1/auth/reporter/password-reset/request"),
            ("POST", "/api/v1/auth/reporter/password-reset/confirm"),
            ("POST", "/api/v1/projects/{projectId}/handover-documents"),
            ("GET", "/api/v1/projects/{projectId}/handover-documents"),
            ("POST", "/api/v1/projects/handover-upload-intents"),
            ("GET", "/api/v1/survey-tasks/{taskId}/eligible-drones"),
            ("GET", "/api/v1/cases/{caseId}/reports"),
            ("GET", "/api/v1/cases/{caseId}/reports/{reportId}/evidence/{evidenceId}/content"),
            ("POST", "/api/v1/reporter-evidence/uploads/{uploadId}/cancel"),
            ("POST", "/api/v1/uploads/{uploadId}/cancel"),
            ("POST", "/api/v1/projects/{projectId}/road-geometry-drafts/{draftId}/submit"),
            ("GET", "/api/v1/projects/{projectId}/road-geometry-submission"),
            ("POST", "/api/v1/projects/{projectId}/road-geometry-drafts/{draftId}/reject"),
            ("GET", "/api/v1/projects/{projectId}/road-sections/{roadSectionId}/versions/{routeVersionId}/segment-sets/{segmentSetId}/pavement-layouts"),
            ("GET", "/api/v1/projects/{projectId}/ai-videos"),
            ("GET", "/api/v1/projects/{projectId}/ai-videos/{workId}/telemetry"),
            ("POST", "/api/v1/projects/{projectId}/ai-videos/{workId}/telemetry-revisions"),
            ("GET", "/api/v1/projects/{projectId}/ai-jobs/{jobId}/detections"),
            ("GET", "/api/v1/projects/{projectId}/candidate-decisions"),
            ("GET", "/api/v1/projects/{projectId}/defects/{defectId}/sources"),
            ("GET", "/api/v1/files/{fileId}/thumbnail/content"),
            ("GET", "/api/v1/files/{fileId}/preview"),
            ("GET", "/api/v1/files/{fileId}/preview/content"),
            ("POST", "/api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/observations"),
            ("POST", "/api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/observation-grants"),
            ("POST", "/api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/observation-grants/{grantId}/revoke"),
            ("GET", "/api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/observation-grants"),
            ("POST", "/api/v1/projects/{projectId}/field-observations/{observationId}/submissions"),
            ("POST", "/api/v1/projects/{projectId}/field-observations/{observationId}/decisions"),
            ("GET", "/api/v1/projects/{projectId}/field-observations"),
            ("GET", "/api/v1/projects/{projectId}/field-observations/{observationId}"),
            ("POST", "/api/v1/files/{fileId}/preview/retry")
        };
        Assert.Empty(expected.Except(actual));
        Assert.Empty(additions.Except(actual));
        Assert.Empty(actual.Except(expected).Except(additions));
    }
}
