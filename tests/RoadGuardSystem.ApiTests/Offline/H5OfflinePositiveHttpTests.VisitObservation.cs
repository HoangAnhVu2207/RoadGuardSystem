using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.Services.Offline;
using Xunit;

namespace RoadGuardSystem.ApiTests.Offline;

public sealed partial class H5OfflinePositiveHttpTests
{
    [Theory]
    [InlineData("DEFECT_NOT_OBSERVED")]
    [InlineData("SITE_INACCESSIBLE")]
    public async Task SignedVisitObservationCommitsWithoutCapturesAndPreservesIncompleteReview(string outcome)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var pm = await fixture.CreateUserAsync("visit-pm-" + suffix, "Current1!", UserRoleCode.ProjectManager);
        var crew = await fixture.CreateUserAsync("visit-crew-" + suffix, "Current1!", UserRoleCode.RepairCrew);
        var sup = await fixture.CreateUserAsync("visit-sup-" + suffix, "Current1!", UserRoleCode.Supervisor);
        var reporter = await fixture.CreateUserAsync("visit-reporter-" + suffix, "Current1!", UserRoleCode.Reporter);
        var scope = await SeedAsync(pm.Id, crew.Id, sup.Id, reporter.Id);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        var field = $"/api/v1/projects/{scope.Project}/field-inspection-tasks";
        var offline = $"/api/v1/projects/{scope.Project}/offline";
        var task = await CreateAcceptedTaskAsync(client, field, scope, pm.UserName!, crew.UserName!, crew.Id);
        var device = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(crew.Id, device.ToString("D"));
        var registration = (await VisitBody(await PostAsync(client, offline + "/devices",
            new OfflineDeviceRegisterInput(device, keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey)), 201)).GetProperty("id").GetGuid();
        var snapshot = await SnapshotAsync(client, offline, registration, task);
        var start = Operation(crew.Id, device, snapshot, task);
        var origin = Guid.NewGuid();
        var visit = new FieldVisitObservation(outcome, DateTimeOffset.UtcNow, "Inspected the assigned scope",
            outcome == "DEFECT_NOT_OBSERVED" ? "Route chainage 0-20 m" : null);
        var submission = new FieldSubmissionInput(origin, start.EffectId, null, [], [], null,
            "MEASUREMENT", null, null, device, visit);
        var operation = new OfflineOperationInput(1, origin, origin, "FIELD_SUBMISSION", crew.Id, device,
            snapshot.SnapshotId, task.TaskId, task.AssignmentId, snapshot.Version, new string('0', 64),
            [start.OriginId], null, FieldSubmission: submission);
        operation = operation with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(operation) };
        OfflineSignedBatchInput Sign(OfflineOperationInput changed)
        {
            var id = Guid.NewGuid();
            return new(id, registration, [start, changed], OfflinePackageAuthentication.SignClaim(
                OfflineWorkflowEngine.CanonicalManifest(scope.Project, id, registration,
                    [OfflineWorkflowEngine.Describe(start), OfflineWorkflowEngine.Describe(changed)]), keys));
        }

        // A signed observation cannot be edited after hashing/signing.
        var signed = Sign(operation);
        var tampered = operation with { FieldSubmission = submission with { VisitObservation = visit with { Detail = "Changed" } } };
        Assert.NotEqual(operation.CorePayloadHash, OfflineWorkflowEngine.FieldCoreHash(tampered));
        var rejected = await PostAsync(client, offline + "/sync", signed with { Operations = [start, tampered] });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        // Empty captures do not bypass the dependency gate.
        var blockedOrigin = Guid.NewGuid();
        var blocked = operation with
        {
            OriginId = blockedOrigin,
            EffectId = blockedOrigin,
            FieldSubmission = submission with { OriginId = blockedOrigin, VisitObservation = null }
        };
        blocked = blocked with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(blocked) };
        var waitingOrigin = Guid.NewGuid();
        var waiting = operation with
        {
            OriginId = waitingOrigin,
            EffectId = waitingOrigin,
            Dependencies = [start.OriginId, blockedOrigin],
            FieldSubmission = submission with { OriginId = waitingOrigin }
        };
        waiting = waiting with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(waiting) };
        var dependencyBatch = Guid.NewGuid();
        var pending = await VisitBody(await PostAsync(client, offline + "/sync", new OfflineSignedBatchInput(dependencyBatch,
            registration, [start, blocked, waiting], OfflinePackageAuthentication.SignClaim(OfflineWorkflowEngine.CanonicalManifest(
                scope.Project, dependencyBatch, registration, [OfflineWorkflowEngine.Describe(start),
                    OfflineWorkflowEngine.Describe(blocked), OfflineWorkflowEngine.Describe(waiting)]), keys))), 200);
        var dependent = pending.GetProperty("items")[2];
        Assert.False(dependent.GetProperty("durableAcknowledgment").GetBoolean());
        Assert.Equal("WAITING_DEPENDENCY", dependent.GetProperty("admission").GetProperty("status").GetString());
        Assert.Empty(dependent.GetProperty("admission").GetProperty("captures").EnumerateArray());

        // A supplied capture still needs a valid declaration and a verified upload even with a visit.
        foreach (var checksum in new[] { "bad", new string('a', 64) })
        {
            var captureOrigin = Guid.NewGuid(); var evidenceOrigin = Guid.NewGuid();
            var captured = operation with
            {
                OriginId = evidenceOrigin,
                EffectId = evidenceOrigin,
                FieldSubmission = submission with
                {
                    OriginId = evidenceOrigin,
                    Evidence =
                    [new(captureOrigin, null, "MEASUREMENT", checksum, "image/png", DateTimeOffset.UtcNow, null, 1)]
                }
            };
            captured = captured with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(captured) };
            var evidenceResult = await VisitBody(await PostAsync(client, offline + "/sync", Sign(captured)), 200);
            Assert.False(evidenceResult.GetProperty("items")[1].GetProperty("durableAcknowledgment").GetBoolean());
            Assert.Contains(checksum == "bad" ? "evidence_declaration_invalid" : "evidence_upload_required", evidenceResult.GetRawText());
        }

        // No observation, empty/invalid observation, repair hybrids and a measurement mixed into
        // the exception must not create a submission. Re-sign each payload to exercise business validation.
        FieldSubmissionInput[] invalid =
        [
            submission with { VisitObservation = null },
            submission with { VisitObservation = visit with { Outcome = "UNKNOWN" } },
            submission with { VisitObservation = visit with { Detail = " " } },
            submission with { VisitObservation = visit with { OccurredAt = default } },
            submission with { VisitObservation = visit with { InspectedArea = outcome == "DEFECT_NOT_OBSERVED" ? null : "not allowed" } },
            submission with { CaptureType = "REPAIR_CLAIM", Repaired = true },
            submission with { Repaired = false },
            submission with { UnrepairedReason = "hybrid" },
            submission with { Measurements = [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null, "assigned scope", "FIELD", "measured", null)] }
        ];
        foreach (var badInput in invalid)
        {
            var badOrigin = Guid.NewGuid();
            var bad = operation with { OriginId = badOrigin, EffectId = badOrigin, FieldSubmission = badInput with { OriginId = badOrigin } };
            bad = bad with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(bad) };
            var response = await PostAsync(client, offline + "/sync", Sign(bad));
            if (badInput.VisitObservation is null)
            {
                var body = await VisitBody(response, 200);
                Assert.False(body.GetProperty("items")[1].GetProperty("durableAcknowledgment").GetBoolean());
                Assert.Contains("evidence_declaration_required", body.GetRawText());
            }
            else await VisitBody(response, 400);
        }
        await using (var before = fixture.CreateDbContext())
            Assert.False(await before.Set<FieldInspectionSubmission>().AnyAsync(s => s.TaskId == task.TaskId));

        // First start may already be durable from the rejected batch, and is replayed exactly once.
        // Use a fresh origin after the negative payloads bound their hashes to the original origin.
        origin = Guid.NewGuid();
        operation = operation with { OriginId = origin, EffectId = origin, FieldSubmission = submission with { OriginId = origin } };
        operation = operation with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(operation) };
        signed = Sign(operation);
        var committed = await VisitBody(await PostAsync(client, offline + "/sync", signed), 200);
        var result = committed.GetProperty("items")[1];
        Assert.True(result.GetProperty("durableAcknowledgment").GetBoolean(), result.GetRawText());
        Assert.Equal("COMMITTED", result.GetProperty("admission").GetProperty("status").GetString());
        Assert.Empty(result.GetProperty("admission").GetProperty("captures").EnumerateArray());
        await LoginAsync(client, crew.UserName!);
        var receipt = await VisitBody(await client.GetAsync(offline + $"/origins/{origin}"), 200);
        Assert.True(receipt.GetProperty("durableAcknowledgment").GetBoolean());
        await VisitBody(await PostAsync(client, offline + "/sync", signed), 200);
        await using var db = fixture.CreateDbContext();
        var saved = Assert.Single(await db.Set<FieldInspectionSubmission>().Where(s => s.TaskId == task.TaskId).ToArrayAsync());
        Assert.Equal("INCOMPLETE", saved.Readiness);
        Assert.Contains(outcome, saved.MissingReasonsJson);
        Assert.Empty(await db.Set<FieldInspectionEvidenceLink>().Where(e => e.TaskId == task.TaskId).ToArrayAsync());
        Assert.Single(await db.Set<FieldTaskStartOrigin>().Where(s => s.TaskId == task.TaskId).ToArrayAsync());
        Assert.Single(await db.Set<OfflineOperationResult>().Where(r => r.OriginId == origin && r.DurableAck).ToArrayAsync());
        var readback = await VisitBody(await client.GetAsync(field + $"/{task.TaskId}/submissions/{saved.Id}"), 200);
        Assert.Equal(outcome, readback.GetProperty("visitObservation").GetProperty("outcome").GetString());
        Assert.Equal(visit.Detail, readback.GetProperty("visitObservation").GetProperty("detail").GetString());
        Assert.Equal(visit.InspectedArea, readback.GetProperty("visitObservation").GetProperty("inspectedArea").GetString());
        await LoginAsync(client, pm.UserName!);
        foreach (var decision in new[] { "CONFIRM", "NO_DEFECT" })
        {
            var current = await client.GetFromJsonAsync<JsonElement>(field + "/" + task.TaskId);
            var review = await VisitBody(await PostAsync(client, field + $"/{task.TaskId}/reviews",
                new FieldReviewInput(saved.Id, decision, "Review incomplete visit"), current.GetProperty("version").GetString()), 409);
            Assert.Equal("field_result_insufficient", review.GetProperty("code").GetString());
        }
        var latest = await client.GetFromJsonAsync<JsonElement>(field + "/" + task.TaskId);
        await VisitBody(await PostAsync(client, field + $"/{task.TaskId}/reviews",
            new FieldReviewInput(saved.Id, "SUPPLEMENT", "Need measurements and evidence"), latest.GetProperty("version").GetString()), 201);
        // Supplement keeps the immutable first visit and creates a separate revision, not a fake completed result.
        await LoginAsync(client, crew.UserName!);
        latest = await client.GetFromJsonAsync<JsonElement>(field + "/" + task.TaskId);
        var supplement = await VisitBody(await PostAsync(client, field + $"/{task.TaskId}/submissions",
            submission with { OriginId = Guid.NewGuid(), ParentSubmissionId = saved.Id }, latest.GetProperty("version").GetString()), 201);
        Assert.NotEqual(saved.Id, supplement.GetProperty("id").GetGuid());
        Assert.Equal("INCOMPLETE", supplement.GetProperty("readiness").GetString());
        var assignment = await db.FieldInspectionAssignments.SingleAsync(a => a.Id == task.AssignmentId);
        assignment.End(DateTimeOffset.UtcNow, "Revoked after submission");
        await db.SaveChangesAsync();
        var denied = await VisitBody(await PostAsync(client, offline + "/sync", signed), 200);
        Assert.False(denied.GetProperty("items")[1].GetProperty("durableAcknowledgment").GetBoolean());
    }

    private static async Task<JsonElement> VisitBody(HttpResponseMessage response, int expected)
    {
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == expected, $"Expected {expected}, got {(int)response.StatusCode}: {raw}");
        return JsonDocument.Parse(raw).RootElement.Clone();
    }
}
