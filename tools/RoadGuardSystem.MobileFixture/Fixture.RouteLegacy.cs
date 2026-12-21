using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.DTOs.Projects;
using RoadGuardSystem.Repositories.Implementations.Retention;

namespace RoadGuardSystem.MobileFixture;

internal sealed partial class Fixture
{
    private async Task RouteLegacyProofAsync(string caseSet)
    {
        var name = caseSet + "-legacy";
        if (journal.Smoke.ContainsKey(name + ":proof")) return;
        var legacy = journal.Smoke[name];
        var taskId = legacy.GetProperty("taskId").GetGuid();
        var path = $"/api/v1/projects/{legacy.GetProperty("projectId").GetGuid()}/field-inspection-tasks/{taskId}";
        var geometry = await SendAsync("crew-a", path + "/geometry");
        var slab = geometry.Body.GetProperty("slabId").GetString()!;
        var otherSlab = journal.Steps[name + ":as-built"].Input.GetProperty("slabs")[1].GetProperty("key").GetString()!;
        Require(otherSlab != slab, "Legacy negative needs a different actual captured slab.");
        var start = await OnceAsync("crew-a", name + ":proof-start", path + "/start",
            new FieldStartInput(Id(name + ":proof-start-origin"), DateTimeOffset.UtcNow), (await SendAsync("crew-a", path)).ETag);
        var invalid = await OnceAsync("crew-a", name + ":proof-wrong-slab", path + "/submissions",
            new FieldSubmissionInput(Id(name + ":wrong-slab-origin"), start.Body.GetProperty("id").GetGuid(), null, [], [],
                new("POSITION_CHECKLIST", "SLAB_MARKINGS_CONFIRMED", null, null, ObservedSlabId: otherSlab), "MEASUREMENT", null, null),
            (await SendAsync("crew-a", path)).ETag);
        Require(invalid.Body.GetProperty("readiness").GetString() == "INCOMPLETE" &&
            invalid.Body.GetProperty("missingReasons").EnumerateArray().Any(x => x.GetString() == "POSITION_CHECKLIST_INSUFFICIENT"),
            "Legacy proof accepted another slab.");
        await OnceAsync("pm-a", name + ":proof-review", path + "/reviews",
            new FieldReviewInput(invalid.Body.GetProperty("id").GetGuid(), "SUPPLEMENT", "Confirm original slab markings and append evidence"),
            (await SendAsync("pm-a", path)).ETag);
        var receiving = await db.Set<RoadGuardSystem.BusinessObjects.Clocks.BusinessReceivingRequest>().AsNoTracking().SingleAsync(x => x.ScopeId == taskId);
        var receivingPath = $"/api/v1/projects/{legacy.GetProperty("projectId").GetGuid()}/receiving-requests/{receiving.Id}";
        await OnceAsync("crew-a", name + ":proof-ack", receivingPath + "/ack", new { claimedDeviceAt = DateTimeOffset.UtcNow },
            (await SendAsync("crew-a", receivingPath)).ETag);
        // Upload admission resolves the real task project. Keep the helper's project-scoped root exact.
        var originalContext = (project, root);
        Guid image;
        try
        {
            project = legacy.GetProperty("projectId").GetGuid();
            root = $"/api/v1/projects/{project}";
            image = await UploadAsync("crew-a", name + ":proof-photo", "MEASUREMENT", taskId);
        }
        finally { (project, root) = originalContext; }
        var file = await db.Files.AsNoTracking().SingleAsync(x => x.Id == image);
        var valid = await OnceAsync("crew-a", name + ":proof-valid", path + "/submissions",
            new FieldSubmissionInput(Id(name + ":valid-slab-origin"), start.Body.GetProperty("id").GetGuid(), invalid.Body.GetProperty("id").GetGuid(),
                [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null, "Pinned historical slab", "gauge", "measured")],
                [new(Id(name + ":proof-capture"), image, "MEASUREMENT", file.Checksum, file.MimeType, DateTimeOffset.UtcNow, "Pinned slab", file.SizeBytes)],
                new("POSITION_CHECKLIST", "SLAB_MARKINGS_CONFIRMED", null, null, ObservedSlabId: slab), "MEASUREMENT", null, null),
            (await SendAsync("crew-a", path)).ETag);
        Require(valid.Body.GetProperty("readiness").GetString() == "READY", "Legacy slab branch no longer resolves valid evidence.");
        var retained = await SendAsync("crew-a", path + "/geometry");
        Require(retained.Body.GetProperty("layoutRevisionId").GetGuid() == legacy.GetProperty("layoutRevisionId").GetGuid() &&
            retained.Body.GetProperty("mapPublicationId").GetGuid() == legacy.GetProperty("mapPublicationId").GetGuid(), "Legacy proof changed original pins.");
        journal.Smoke[name + ":proof"] = JsonSerializer.SerializeToElement(new
        {
            taskId,
            invalidSlabReadiness = "INCOMPLETE",
            originalSlabReadiness = "READY",
            originalPinsRetained = true
        }, Json);
        await SaveAsync();
    }

    private async Task RouteLegacyAsync(string caseSet)
    {
        var name = caseSet + "-legacy";
        if (journal.Smoke.ContainsKey(name)) return;
        var original = (project, road, route, set, root, type);
        try
        {
            await RouteFoundationAsync(name);
            var plan = await OnceAsync("pm-a", name + ":plan", root + $"/route-versions/{route}/segment-sets/{set}/pavement-plans",
                new PavementPlanCreateInput(new(1, 50, [new(0, 400, 7), new(400, 1000, 8)]), 0.01));
            var planId = plan.Body.GetProperty("id").GetGuid();
            var geometry = plan.Body.GetProperty("geometry").Deserialize<PavementGeometryPreview>(Json)!;
            var sourceFile = await UploadAsync("supervisor", name + ":source-file", "DOCUMENT", project);
            var captured = await OnceAsync("pm-a", name + ":as-built", root + "/pavement-layouts/as-built",
                new AsBuiltLayoutInput(planId, geometry.Slabs.Take(2).Select(x => new AsBuiltSlabInput(x.Key, x.PlannedSequence,
                    x.Footprint, x.LengthMeters, x.WidthMeters, x.DimensionUnknownReason, "OWNED_SYNTHETIC_LEGACY_CAPTURE", sourceFile)).ToArray(),
                    "Synthetic legacy source compatibility; no survey accuracy claim"), plan.ETag);
            var layout = captured.Body.GetProperty("id").GetGuid();
            var map = await OnceAsync("pm-a", name + ":publication", root + "/geometry-map-publications",
                new GeometryMapPublishInput(layout, "SAMPLE", "Owned legacy sample publication"), captured.ETag);
            var mapId = map.Body.GetProperty("publicationId").GetGuid();
            var defect = await DefectAsync(name + ":source");
            var version = (await SendAsync("pm-a", root + "/defects/" + defect)).Body.GetProperty("version").GetString()!;
            var task = await OnceAsync("pm-a", name + ":task", root + "/field-inspection-tasks",
                new FieldTaskCreateInput(defect, version, null, "REPORTER", route, set, layout, geometry.Slabs[0].Key,
                    "PRE_MEASUREMENT", 1, "{}", "Retain actual legacy pins", Actor("crew-a").Id, DateTimeOffset.UtcNow.AddDays(1), mapId));
            var taskId = task.Body.GetProperty("id").GetGuid(); var taskPath = root + "/field-inspection-tasks/" + taskId;
            await OnceAsync("crew-a", name + ":accept", taskPath + "/accept", new FieldTaskActionInput("Read legacy geometry"), (await SendAsync("crew-a", taskPath)).ETag);
            var read = await SendAsync("crew-a", taskPath + "/geometry");
            Require(read.Body.GetProperty("layoutRevisionId").GetGuid() == layout && read.Body.GetProperty("mapPublicationId").GetGuid() == mapId &&
                read.Body.GetProperty("slabId").GetString() == geometry.Slabs[0].Key && read.Body.GetProperty("layout").ValueKind == JsonValueKind.Object,
                "Legacy task geometry lost its slab/layout/publication pins.");
            using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var encryption = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            // Public keys are frozen in the journal; this compatibility probe does not sign operations.
            var registered = await OnceAsync("crew-a", name + ":device", root + "/offline/devices",
                new OfflineDeviceRegisterInput(Id(name + ":device-id"), Convert.ToBase64String(encryption.ExportSubjectPublicKeyInfo()),
                    Convert.ToBase64String(signing.ExportSubjectPublicKeyInfo())));
            var snapshot = await OnceAsync("crew-a", name + ":snapshot", root + "/offline/snapshots",
                new OfflineSnapshotInput(registered.Body.GetProperty("id").GetGuid(), taskId));
            var stored = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(x => x.Id == snapshot.Body.GetProperty("id").GetGuid());
            using var payload = JsonDocument.Parse(stored.SnapshotJson);
            Require(payload.RootElement.GetProperty("layoutRevisionId").GetGuid() == layout &&
                payload.RootElement.GetProperty("mapPublicationId").GetGuid() == mapId &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(stored.SnapshotJson)), Convert.FromHexString(stored.ContentHash)),
                "Legacy snapshot pins or original byte hash changed.");
            var retained = await new PavementRetentionContributor(db).ReadAsync(sourceFile, default);
            Require(retained.Complete && retained.References.Count == 1, "Legacy source file was not protected by retention inventory.");
            await SendAsync("pm-a", root + "/geometry-map-publications/" + mapId);
            var receipt = journal.Steps[name + ":as-built"];
            var replay = await SendAsync(receipt.Actor, receipt.Path, receipt.Input, receipt.Key, receipt.Version, 200);
            Require(replay.Body.GetProperty("id").GetGuid() == layout, "Legacy as-built replay created another resource.");
            journal.Smoke.Add(name, JsonSerializer.SerializeToElement(new
            {
                projectId = project,
                layoutRevisionId = layout,
                mapPublicationId = mapId,
                taskId,
                snapshotId = stored.Id,
                snapshotHashPreserved = true,
                retainedSourceFileId = sourceFile,
                sourceReferences = retained.References.Count,
                readAndReplay = true
            }, Json));
            await SaveAsync();
        }
        finally { (project, road, route, set, root, type) = original; }
    }
}
