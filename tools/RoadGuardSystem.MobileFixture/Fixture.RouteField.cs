using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.DTOs.Inspections;

namespace RoadGuardSystem.MobileFixture;

internal sealed partial class Fixture
{
    private async Task RouteFieldAsync(string caseSet)
    {
        var observations = caseSet + "-observations";
        if (!journal.Sets.ContainsKey(observations))
        {
            var rows = new List<object>();
            foreach (var kind in new[] { "DEFECT_NOT_OBSERVED", "SITE_INACCESSIBLE" })
                rows.Add(await PrepareCaseAsync(observations + ":" + kind, kind));
            journal.Sets.Add(observations, JsonSerializer.SerializeToElement(rows, Json));
            await SaveAsync();
        }
        await SmokeAsync(observations);
        foreach (var decision in new[] { "SUPPLEMENT", "REJECT" })
        {
            var name = caseSet + "-field-" + decision;
            if (journal.Smoke.ContainsKey(name)) continue;
            if (!journal.Sets.TryGetValue(name, out var prepared))
            {
                prepared = JsonSerializer.SerializeToElement(new[] { await PrepareCaseAsync(name, "MEASUREMENT") }, Json);
                journal.Sets.Add(name, prepared); await SaveAsync();
            }
            var task = prepared[0].GetProperty("taskId").GetGuid(); var path = root + "/field-inspection-tasks/" + task;
            var geometry = await SendAsync("crew-a", path + "/geometry");
            foreach (var pin in new[] { "layoutRevisionId", "slabId", "mapPublicationId", "layout" })
                Require(geometry.Body.GetProperty(pin).ValueKind == JsonValueKind.Null, "New task geometry gained pavement pins.");
            var segment = geometry.Body.GetProperty("segments")[0];
            var started = await OnceAsync("crew-a", name + ":start", path + "/start",
                new FieldStartInput(Id(name + ":start-origin"), DateTimeOffset.UtcNow), (await SendAsync("crew-a", path)).ETag);
            var first = await OnceAsync("crew-a", name + ":incomplete", path + "/submissions", new
            {
                originId = Id(name + ":first-origin"),
                startOriginId = started.Body.GetProperty("id").GetGuid(),
                captureType = "MEASUREMENT",
                measurements = Array.Empty<object>(),
                evidence = Array.Empty<object>(),
                locationProof = new { kind = "GPS_CAPTURE", longitude = 105.01, latitude = 9.95 }
            }, (await SendAsync("crew-a", path)).ETag);
            Require(first.Body.GetProperty("readiness").GetString() == "INCOMPLETE" &&
                first.Body.GetProperty("missingReasons").EnumerateArray().Any(x => x.GetString() == "GPS_SOURCE_BINDING_UNAVAILABLE") &&
                first.Body.GetProperty("missingReasons").EnumerateArray().Any(x => x.GetString() == "EVIDENCE_MISSING"),
                "Missing evidence/GPS-only source unexpectedly became ready.");
            await OnceAsync("pm-a", name + ":refused-confirm", path + "/reviews",
                new FieldReviewInput(first.Body.GetProperty("id").GetGuid(), "CONFIRM", "Missing evidence must remain insufficient"),
                (await SendAsync("pm-a", path)).ETag, 409);
            var review = await OnceAsync("pm-a", name + ":review", path + "/reviews",
                new FieldReviewInput(first.Body.GetProperty("id").GetGuid(), decision, "Capture evidence in the same source lineage"),
                (await SendAsync("pm-a", path)).ETag);
            Require(review.Body.GetProperty("receiptActivation").GetString() == "BUSINESS_ACK_REQUIRED", "Supplement silently activated a new window.");
            var receiving = await db.Set<BusinessReceivingRequest>().AsNoTracking().SingleAsync(x => x.ScopeId == task);
            var receivingPath = root + "/receiving-requests/" + receiving.Id;
            var receive = await SendAsync("crew-a", receivingPath);
            await OnceAsync("crew-a", name + ":ack", receivingPath + "/ack", new { claimedDeviceAt = DateTimeOffset.UtcNow }, receive.ETag);
            var image = await UploadAsync("crew-a", name + ":measurement-photo", "MEASUREMENT", task);
            var file = await db.Files.AsNoTracking().SingleAsync(x => x.Id == image);
            var complete = await OnceAsync("crew-a", name + ":complete", path + "/submissions", new FieldSubmissionInput(
                Id(name + ":complete-origin"), started.Body.GetProperty("id").GetGuid(), first.Body.GetProperty("id").GetGuid(),
                [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null, "Assigned route scope", "gauge", "measured")],
                [new(Id(name + ":capture"), image, "MEASUREMENT", file.Checksum, file.MimeType, DateTimeOffset.UtcNow, "Observed position", file.SizeBytes)],
                new("POSITION_CHECKLIST", "SEGMENT_MARKINGS_CONFIRMED", null, null, ObservedSegmentId: segment.GetProperty("id").GetGuid(),
                    ObservedChainageMeters: segment.GetProperty("fromOffsetMeters").GetDouble() + 1), "MEASUREMENT", null, null),
                (await SendAsync("crew-a", path)).ETag);
            Require(complete.Body.GetProperty("readiness").GetString() == "READY", "Route/segment measurement was not ready.");
            await OnceAsync("pm-a", name + ":confirm", path + "/reviews",
                new FieldReviewInput(complete.Body.GetProperty("id").GetGuid(), "CONFIRM", "Confirm source-linked complete measurements"),
                (await SendAsync("pm-a", path)).ETag);
            var history = await SendAsync("pm-a", path + "/history");
            Require((await SendAsync("crew-a", path)).Body.GetProperty("status").GetString() == "Completed", "FIELD did not complete after review.");
            Require(await db.Set<FieldInspectionSubmission>().CountAsync(x => x.TaskId == task) == 2, "FIELD lineage lost or duplicated a revision.");
            journal.Smoke.Add(name, JsonSerializer.SerializeToElement(new
            {
                taskId = task,
                firstSubmissionId = first.Body.GetProperty("id").GetGuid(),
                submissionId = complete.Body.GetProperty("id").GetGuid(),
                firstReadiness = "INCOMPLETE",
                finalReadiness = "READY",
                decision,
                historyRetained = history.Status == 200,
                finalState = "Completed"
            }, Json));
            await SaveAsync();
        }
    }
}
