using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.IntegrationTests.Repairs;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Offline;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Offline;

public sealed class FastTrackOfflineLateClaimSqlTests(IdentitySqlServerFixture sql) : IClassFixture<IdentitySqlServerFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FastTrackOfflineLateClaimRequiresRetainedExpiryOnlyOutcome(bool expiryOnly)
    {
        await using var db = sql.CreateDbContext();
        var sourceData = await H4GenuineRepairSource.Seed(db, sql);
        var coverageRepository = new RoadCoverageRepository(db, TimeProvider.System);
        var state = await ND01OriginalWindowFixture.Prepare(db, new(sourceData.Pm, sourceData.Crew, sourceData.Supervisor,
            sourceData.Project, sourceData.Road, sourceData.Route, sourceData.Set, sourceData.Defect), "valid",
            confirmCoverage: command => coverageRepository.ConfirmAsync(command with
            {
                Input = command.Input with { ApplicableToUtc = DateTimeOffset.UtcNow.AddHours(6) }
            }, default));
        using var keys = state.Keys;
        var binding = await db.Set<RepairFieldTaskBinding>().AsNoTracking().SingleAsync(x => x.ItemId == state.Item);
        var previous = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(x => x.Id == state.Operation.SnapshotId);
        var coverage = await db.Set<RoadCoverageMapping>().AsNoTracking().SingleAsync(x => x.ProjectId == binding.ProjectId);
        var issued = state.First.VerifiedOriginalAt!.Value;
        var executionExpires = FastTrackOfflineAuthority.ExecutionDeadline(issued, state.Expiry, coverage.ApplicableToUtc);
        var received = FastTrackOfflineAuthority.SyncDeadline(executionExpires);
        Assert.Equal(coverage.ApplicableToUtc, executionExpires);
        Assert.True(received > coverage.ApplicableToUtc);
        var snapshotId = Guid.NewGuid();
        var authority = new FastTrackOfflineAuthority(state.Authorization, binding.ProjectId, snapshotId, binding.TaskId,
            binding.ItemId, binding.Id, binding.AssignmentId, binding.CrewId, state.Device.Id, binding.PolicyRevisionId!.Value,
            binding.PolicyContentHash!, binding.ChecklistVersion, binding.LocationVersion, coverage.Id, RoadCoverageResolver.Hash(coverage),
            issued, executionExpires, received);
        var snapshotPayload = JsonNode.Parse(previous.SnapshotJson)!.AsObject();
        snapshotPayload[FastTrackOfflineAuthority.SnapshotProperty] = JsonSerializer.SerializeToNode(authority, Json);
        db.Add(OfflineTaskSnapshot.Capture(snapshotId, previous.ProjectId, previous.TaskId, previous.AssignmentId,
            previous.OriginalActorId, previous.DeviceRegistrationId, previous.TaskVersion, previous.AssignmentHash,
            snapshotPayload.ToJsonString(Json), issued));

        var startInput = state.Operation.Repair!.Start! with { ClaimedAt = issued.AddMinutes(1) };
        var anchor = new OfflineTimeObservation(Guid.NewGuid(), new string('b', 64), "MILLISECONDS", 0, 60000,
            "ANDROID_BOOT_COUNT", "1", true);
        var start = state.Operation with
        {
            SchemaVersion = 2,
            SnapshotId = snapshotId,
            TimeObservation = anchor,
            CorePayloadHash = RepairCoreHash.ExecutionStart(binding.TaskId, binding.ItemId, binding.CrewId, startInput),
            Repair = new(binding.ItemId, "execution-start", Start: startInput)
        };
        var finishId = Guid.NewGuid(); var reportId = Guid.NewGuid();
        var finishInput = new RepairExecutionFinishInput(finishId, start.EffectId, issued.AddMinutes(2), state.Device.DeviceId);
        var finish = start with
        {
            OriginId = finishId,
            EffectId = finishId,
            Kind = "REPAIR_EXECUTION_FINISH",
            Dependencies = [start.OriginId],
            TimeObservation = anchor with { EventMonotonicMilliseconds = 120000 },
            CorePayloadHash = RepairCoreHash.ExecutionFinish(binding.TaskId, binding.ItemId, binding.CrewId, finishInput),
            Repair = new(binding.ItemId, "execution-finish", Finish: finishInput)
        };
        FieldSubmissionInput submission = new(reportId, state.First.Id, null, null,
            [new(Guid.NewGuid(), null, "AFTER", new string('c', 64), "image/png", finishInput.ClaimedAt, "POST_REPAIR_CAPTURE", 1)],
            null, "REPAIR_CLAIM", true, null, state.Device.DeviceId);
        var report = start with
        {
            SchemaVersion = 1,
            OriginId = reportId,
            EffectId = reportId,
            Kind = "FIELD_SUBMISSION",
            Dependencies = [finishId],
            TimeObservation = null,
            Repair = null,
            FieldSubmission = submission
        };
        report = report with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(report) };
        OfflineOperationInput[] operations = [start, finish, report];
        var batchId = Guid.NewGuid(); var transportId = Guid.NewGuid();
        var manifest = OfflineWorkflowEngine.CanonicalManifest(binding.ProjectId, transportId, state.Device.Id,
            operations.Select(OfflineWorkflowEngine.Describe).ToArray());
        var signature = OfflinePackageAuthentication.SignClaim(manifest, keys);
        db.Add(OfflineSyncBatch.ReceiveAuthenticated(batchId, binding.ProjectId, transportId, state.Device.Id, binding.CrewId,
            null, null, Encoding.UTF8.GetString(manifest), signature,
            Encoding.UTF8.GetString(OfflineWorkflowEngine.CanonicalAttachedPayload(transportId, state.Device.Id, operations, signature)), received));
        foreach (var operation in operations)
        {
            var operationBinding = OfflineOperationBinding.Bind(Guid.NewGuid(), binding.ProjectId, operation.OriginId,
                operation.EffectId, operation.Kind, operation.CorePayloadHash, OfflineWorkflowEngine.EnvelopeHash(operation),
                binding.CrewId, state.Device.Id, binding.TaskId, binding.AssignmentId, snapshotId,
                JsonSerializer.Serialize(operation, Json), received, operation.Repair?.ResourceId);
            var admissionId = Guid.NewGuid();
            var estimated = operation.OriginId == start.OriginId ? startInput.ClaimedAt : finishInput.ClaimedAt;
            var assessment = operation.TimeObservation is { } observation ? new OfflineTimeAssessment(OfflineTimeEvaluator.Algorithm,
                1, "CONSISTENT_UNDER_ASSUMPTIONS", [], observation.AnchorId, observation.AnchorVersion, observation, received,
                estimated, AdmissionId: admissionId) : null;
            db.AddRange(operationBinding, OfflineOperationAdmission.Record(admissionId, binding.ProjectId, batchId,
                operationBinding.Id, binding.CrewId, UserRoleCode.RepairCrew, null,
                JsonSerializer.Serialize(new { fastTrackOfflineAuthorityId = state.Authorization, timeAssessment = assessment }, Json), received));
            var isStart = operation.OriginId == start.OriginId;
            db.Add(OfflineOperationResult.Record(Guid.NewGuid(), binding.ProjectId, batchId, admissionId, operation.OriginId,
                null, isStart ? "CONFLICT" : "PENDING_DEPENDENCY",
                isStart ? OfflineAdmissionRejectedException.FastTrackExpiryCode : "dependency_not_committed",
                "UNCERTAIN", "UNKNOWN", null, null, isStart && expiryOnly ? OfflineAdmissionRejectedException.FastTrackExpiryOnlyOutcome : "{}",
                null, received));
        }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();

        var source = await RepairLateClaimSource.ReadAsync(db, binding, start.OriginId, finishId, default);
        if (expiryOnly)
        {
            Assert.NotNull(source);
            Assert.Equal(snapshotId, source.Authority!.SnapshotId);
            Assert.Equal(batchId, source.View.FinishBatchId);
            Assert.Equal(reportId, source.Report!.Operation.OriginId);
            Assert.Null(await RepairLateClaimSource.ReadAsync(db, binding, start.OriginId, Guid.NewGuid(), default));

            var signed = Assert.Single(submission.Evidence!);
            var file = StoredFile.Create(Guid.NewGuid(), "private/ft-p1-late/" + Guid.NewGuid(), "after.png", signed.MediaType,
                signed.SizeBytes!.Value, signed.ChecksumSha256, binding.CrewId, received, null);
            var upload = UploadSession.Create(Guid.NewGuid(), file.Id, binding.CrewId, file.StorageUri, "AFTER", signed.MediaType,
                file.SizeBytes, signed.ChecksumSha256, 8388608, received.AddHours(24));
            upload.StartUploading("fixture", received);
            db.AddRange(file, upload, FileScope.Create(Guid.NewGuid(), file.Id, binding.ProjectId, binding.TaskId,
                binding.CrewId, "AFTER", received));
            await db.SaveChangesAsync();
            upload.StartVerification(Convert.ToBase64String(upload.RowVersion), received); await db.SaveChangesAsync();
            upload.MarkVerified(); await db.SaveChangesAsync();
            db.Add(OfflineEvidenceCaptureReference.Bind(Guid.NewGuid(), binding.ProjectId, binding.TaskId,
                source.Report.Admission.Id, source.Report.Binding.Id, signed.CaptureOriginId, binding.CrewId, binding.CrewId,
                null, file.Id, upload.Id, "AFTER", signed.ChecksumSha256, signed.MediaType, signed.CapturedAt, "{}", received));
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();

            var clock = new Clock(received);
            var late = new RepairLateClaimRepository(db, new(db), new(db, new(db), clock), clock);
            var crew = new RepairLateClaimScope(binding.CrewId, UserRoleCode.RepairCrew, binding.ProjectId,
                state.Package, binding.ItemId, binding.TaskId);
            var draft = await late.CreateAsync(crew, new(start.OriginId, "batch outside intake window"), Guid.NewGuid().ToString(), default);
            Assert.Equal(201, draft.Status);
            var claimId = Assert.IsType<JsonElement>(draft.Value).GetProperty("id").GetGuid();
            var supplied = new RepairLateClaimEvidenceInput(file.Id, signed.ChecksumSha256, signed.CapturedAt!.Value);
            var mismatched = await late.SubmitAsync(crew, claimId, new(finishId, true, "mismatched evidence",
                [supplied with { FileId = Guid.NewGuid() }]), Guid.NewGuid().ToString(), draft.Version!, default);
            Assert.Equal("late_claim_evidence_source_mismatch", mismatched.Code);
            var submitted = await late.SubmitAsync(crew, claimId, new(finishId, true, "review completed result", [supplied]),
                Guid.NewGuid().ToString(), draft.Version!, default);
            Assert.Equal(201, submitted.Status);
            var pm = crew with { ActorId = state.Source.Pm, Role = UserRoleCode.ProjectManager };
            var reviewed = await late.DecideAsync(pm, claimId, new("ACCEPT_RESULT", "result-only evidence", true, true, true),
                Guid.NewGuid().ToString(), submitted.Version!, default);
            Assert.Equal(201, reviewed.Status);
            var result = Assert.IsType<JsonElement>(reviewed.Value);
            Assert.Equal("ACCEPTED_RESULT_ONLY", result.GetProperty("state").GetString());
            Assert.False(result.GetProperty("formalRepairResolved").GetBoolean());
            Assert.False(result.GetProperty("originalTimeVerified").GetBoolean());
            Assert.False(await db.Set<RepairExecutionStart>().AnyAsync(row => row.ItemId == state.Item));
            Assert.False(await db.Set<OfflineOperationResult>().AnyAsync(row => row.ProjectId == state.Source.Project && row.DurableAck));
        }
        else Assert.Null(source);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
