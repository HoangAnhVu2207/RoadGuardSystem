using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.Services.Offline;
using RoadGuardSystem.DTOs.Repairs;

namespace RoadGuardSystem.MobileFixture;

internal sealed partial class Fixture
{
    private async Task SmokeAsync(string caseSet)
    {
        if (journal.Smoke.ContainsKey(caseSet)) return;
        // This is the CLI client's own key, not an app/server escrow key. Stored only in a private
        // owned volume for crash recovery; never exported into the public manifest or Git.
        var keyPath = "/progress/" + Id(caseSet).ToString("N") + ".keys.private.json";
        if (!File.Exists(keyPath))
        {
            using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var encryption = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            await File.WriteAllTextAsync(keyPath, JsonSerializer.Serialize(new
            {
                owner,
                signingPrivate = Convert.ToBase64String(signing.ExportPkcs8PrivateKey()),
                encryptionPublic = Convert.ToBase64String(encryption.ExportSubjectPublicKeyInfo())
            }, Json));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        using var keyFile = JsonDocument.Parse(await File.ReadAllTextAsync(keyPath));
        Require(keyFile.RootElement.GetProperty("owner").GetString() == owner, "Smoke key ownership mismatch.");
        using var key = ECDsa.Create(); key.ImportPkcs8PrivateKey(Convert.FromBase64String(keyFile.RootElement.GetProperty("signingPrivate").GetString()!), out _);
        var publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var device = Id(caseSet + ":smoke-device");
        var offline = root + "/offline";
        var registered = await OnceAsync("crew-a", caseSet + ":device", offline + "/devices", new OfflineDeviceRegisterInput(device,
            keyFile.RootElement.GetProperty("encryptionPublic").GetString()!, publicKey));
        var registration = registered.Body.GetProperty("id").GetGuid();
        var proofs = new List<object>();
        foreach (var row in journal.Sets[caseSet].EnumerateArray())
        {
            var name = row.GetProperty("name").GetString()!;
            var kind = row.GetProperty("kind").GetString()!;
            var task = row.GetProperty("taskId").GetGuid();
            var snap = await OnceAsync("crew-a", name + ":snapshot", offline + "/snapshots", new OfflineSnapshotInput(registration, task));
            var snapshot = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(s => s.Id == snap.Body.GetProperty("id").GetGuid());
            OfflineOperationInput[] operations;
            var origin = Id(name + ":signed-origin");
            if (kind == "FAST_TRACK")
            {
                var item = row.GetProperty("itemId").GetGuid();
                var start = new RoadGuardSystem.DTOs.Repairs.RepairExecutionStartInput(origin,
                    row.GetProperty("firstStartOriginId").GetGuid(), DateTimeOffset.UtcNow,
                    row.GetProperty("assessmentId").GetGuid(), device);
                operations = [new(1, origin, origin, "REPAIR_EXECUTION_START", Actor("crew-a").Id, device,
                    snapshot.Id, task, snapshot.AssignmentId, snapshot.TaskVersion,
                    RepairCoreHash.ExecutionStart(task, item, Actor("crew-a").Id, start), [], null,
                    Repair: new(item, "execution-start", Start: start))];
            }
            else
            {
                var first = Id(name + ":signed-field-start");
                var start = new OfflineOperationInput(1, first, first, "FIELD_START", Actor("crew-a").Id, device,
                    snapshot.Id, task, snapshot.AssignmentId, snapshot.TaskVersion, new string('0', 64), [], null,
                    FieldStart: new(first, DateTimeOffset.UtcNow, device));
                start = start with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(start) };
                var submission = new FieldSubmissionInput(origin, first, null, [], [], null, "MEASUREMENT", null, null, device,
                    new(kind, DateTimeOffset.UtcNow, "Owned local HTTP signed observation", kind == "DEFECT_NOT_OBSERVED" ? "Assigned synthetic route scope" : null));
                var submit = new OfflineOperationInput(1, origin, origin, "FIELD_SUBMISSION", Actor("crew-a").Id, device,
                    snapshot.Id, task, snapshot.AssignmentId, snapshot.TaskVersion, new string('0', 64), [first], null,
                    FieldSubmission: submission);
                submit = submit with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(submit) };
                operations = [start, submit];
            }
            var batch = Id(name + ":signed-batch");
            var canonical = OfflineWorkflowEngine.CanonicalManifest(project, batch, registration, operations.Select(OfflineWorkflowEngine.Describe).ToArray());
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            digest.AppendData(Encoding.UTF8.GetBytes("roadguard.h5.direct-sync.v1\0")); digest.AppendData(canonical);
            var signature = Convert.ToBase64String(key.SignHash(digest.GetHashAndReset(), DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            OfflinePackageAuthentication.VerifyClaim(canonical, signature, publicKey);
            var signed = new OfflineSignedBatchInput(batch, registration, operations, signature);
            var committed = await OnceAsync("crew-a", name + ":sync", offline + "/sync", signed, expected: 200);
            var result = committed.Body.GetProperty("items").EnumerateArray().Last();
            Require(result.GetProperty("durableAcknowledgment").GetBoolean(), "Signed operation was not committed; inspect non-secret result in private journal.");
            var replay = await SendAsync("crew-a", offline + "/sync", journal.Steps[name + ":sync"].Input, Guid.NewGuid().ToString());
            Require(replay.Body.GetProperty("items").EnumerateArray().Last().GetProperty("durableAcknowledgment").GetBoolean(), "Signed replay was not durable.");
            var receipt = await SendAsync("crew-a", offline + $"/origins/{origin}");
            Require(receipt.Body.GetProperty("durableAcknowledgment").GetBoolean(), "Receipt not durable.");
            Require(await db.Set<OfflineOperationResult>().CountAsync(r => r.ProjectId == project && r.OriginId == origin && r.DurableAck) == 1, "Duplicate durable acknowledgment.");
            if (kind == "FAST_TRACK")
                Require(await db.Set<RepairExecutionStart>().CountAsync(s => s.ItemId == row.GetProperty("itemId").GetGuid()) == 1, "Duplicate Fast Track start.");
            else
            {
                var submission = await db.Set<FieldInspectionSubmission>().AsNoTracking().SingleAsync(s => s.TaskId == task);
                Require(submission.Readiness == "INCOMPLETE" && submission.MissingReasonsJson.Contains(kind, StringComparison.Ordinal), "Observation changed readiness.");
                var read = await SendAsync("crew-a", root + $"/field-inspection-tasks/{task}/submissions/{submission.Id}");
                Require(read.Body.GetProperty("visitObservation").GetProperty("outcome").GetString() == kind, "Observation readback differs.");
            }
            proofs.Add(new { kind, taskId = task, originId = origin, status = 200, receipt = receipt.Body, replayExactlyOnce = true });
        }
        journal.Smoke.Add(caseSet, JsonSerializer.SerializeToElement(proofs, Json)); await SaveAsync();
    }
}
