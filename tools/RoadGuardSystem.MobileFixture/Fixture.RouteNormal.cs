using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.DTOs.Repairs;

namespace RoadGuardSystem.MobileFixture;

internal sealed partial class Fixture
{
    private async Task RouteNormalAsync(string caseSet)
    {
        var name = caseSet + "-normal";
        if (journal.Smoke.ContainsKey(name)) return;
        if (!journal.Sets.TryGetValue(name, out var prepared))
        {
            prepared = JsonSerializer.SerializeToElement(new[] { await PrepareCaseAsync(name, "NORMAL") }, Json);
            journal.Sets.Add(name, prepared); await SaveAsync();
        }
        var row = prepared[0]; var task = row.GetProperty("taskId").GetGuid(); var item = row.GetProperty("itemId").GetGuid();
        var itemPath = root + $"/repair-packages/{row.GetProperty("packageId").GetGuid()}/items/{item}";
        var execution = itemPath + $"/tasks/{task}"; var taskPath = root + "/field-inspection-tasks/" + task;
        var first = await OnceAsync("crew-a", name + ":field-start", taskPath + "/start",
            new FieldStartInput(Id(name + ":first-origin"), DateTimeOffset.UtcNow), (await SendAsync("crew-a", taskPath)).ETag);
        var before = await UploadAsync("crew-a", name + ":before", "BEFORE", task);
        var beforeFile = await db.Files.AsNoTracking().SingleAsync(x => x.Id == before);
        var assess = await OnceAsync("crew-a", name + ":assessment", execution + "/assessment",
            new RepairMeasurementAssessmentInput(Id(name + ":assessment-origin"), first.Body.GetProperty("id").GetGuid(),
                [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null, "Assigned scope", "gauge", "measured")],
                [new(Id(name + ":before-capture"), before, "BEFORE", beforeFile.Checksum, beforeFile.MimeType, DateTimeOffset.UtcNow, "Observed assigned scope", beforeFile.SizeBytes)],
                new("POSITION_CHECKLIST", "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", null, null, ObservedRouteVersionId: route, ObservedChainageMeters: 1)),
            (await SendAsync("pm-a", itemPath)).ETag);
        Require(assess.Body.GetProperty("readiness").GetString() == "READY", "Normal pre-execution assessment not ready.");
        var start = await OnceAsync("crew-a", name + ":execution-start", execution + "/execution-start",
            new RepairExecutionStartInput(Id(name + ":execution-start-origin"), first.Body.GetProperty("id").GetGuid(),
                DateTimeOffset.UtcNow, assess.Body.GetProperty("id").GetGuid()), (await SendAsync("pm-a", itemPath)).ETag);
        var finish = await OnceAsync("crew-a", name + ":execution-finish", execution + "/execution-finish",
            new RepairExecutionFinishInput(Id(name + ":execution-finish-origin"), start.Body.GetProperty("id").GetGuid(), DateTimeOffset.UtcNow),
            (await SendAsync("pm-a", itemPath)).ETag);
        var after = await UploadAsync("crew-a", name + ":after", "AFTER", task);
        var file = await db.Files.AsNoTracking().SingleAsync(x => x.Id == after);
        var submitted = await OnceAsync("crew-a", name + ":submission", taskPath + "/submissions", new
        {
            originId = Id(name + ":submission-origin"),
            startOriginId = first.Body.GetProperty("id").GetGuid(),
            captureType = "REPAIR_CLAIM",
            repaired = true,
            measurements = new[] { new { sampleId = "depth", type = "DepressionDepth", value = 0, state = "KNOWN", dimension = "LENGTH",
                unit = "mm", locationReason = "Assigned scope", instrument = "gauge", method = "measured" } },
            evidence = new[] { new { captureOriginId = Id(name + ":after-capture"), fileId = after, purpose = "AFTER", checksumSha256 = file.Checksum,
                mediaType = file.MimeType, capturedAt = DateTimeOffset.UtcNow, attemptChecklist = "POST_REPAIR_CAPTURE" } },
            locationProof = new { kind = "POSITION_CHECKLIST", checklist = "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", observedRouteVersionId = route, observedChainageMeters = 1 }
        }, (await SendAsync("crew-a", taskPath)).ETag);
        await OnceAsync("crew-a", name + ":attempt", execution + "/attempts",
            new RepairAttemptSubmitInput(submitted.Body.GetProperty("id").GetGuid(), submitted.Body.GetProperty("contentHash").GetString()!,
                finish.Body.GetProperty("id").GetGuid()), (await SendAsync("pm-a", itemPath)).ETag);
        await OnceAsync("pm-a", name + ":review", execution + "/attempts/reviews",
            new RepairAttemptReviewInput(submitted.Body.GetProperty("id").GetGuid(), "ACCEPT", "PM accepts current Normal after evidence"),
            (await SendAsync("pm-a", itemPath)).ETag);
        await OnceAsync("supervisor", name + ":final", itemPath + "/final-confirmation",
            new { reason = "Supervisor final confirmation of the owned Normal result" }, (await SendAsync("pm-a", itemPath)).ETag);
        var final = await SendAsync("pm-a", itemPath);
        Require(final.Body.GetProperty("state").GetString() == "Confirmed", "Normal did not reach Supervisor final confirmation.");
        var receipt = journal.Steps[name + ":final"];
        await SendAsync(receipt.Actor, receipt.Path, receipt.Input, receipt.Key, receipt.Version, 200);
        journal.Smoke.Add(name, JsonSerializer.SerializeToElement(new
        {
            taskId = task,
            itemId = item,
            finalState = "Confirmed",
            afterUploadVerified = true,
            finalReplay = true,
            executionSource = "VERIFIED_ONLINE"
        }, Json));
        await SaveAsync();
    }
}
