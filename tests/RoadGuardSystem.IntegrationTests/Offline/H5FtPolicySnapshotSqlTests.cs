using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Warranties;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.IntegrationTests.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Files;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Repositories.Options;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Offline;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Offline;

public sealed class H5FtPolicySnapshotSqlTests(IdentitySqlServerFixture sql) : IClassFixture<IdentitySqlServerFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(8, 1, false)]
    [InlineData(36, 1, true)]
    [InlineData(36, 80, false)]
    public async Task PublishedTestOnlyFtPolicyIsPinnedAndDownloadedForCurrentCrewWithoutExecution(
        int coverageHours, int syncDelayHours, bool startedOnline)
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var defect = await db.Defects.AsNoTracking().SingleAsync(row => row.Id == source.Defect);
        await RoadGuardSystem.TestFixtures.FixedDefectCatalogFixture.SeedAsync(db);
        var policies = new RepairPolicyRepository(db, new IdempotencyOperationService(db), TimeProvider.System);
        var definition = new RepairPolicyDefinition(defect.DefectTypeCode, "TEST_ONLY-ft-checklist-v1",
            [new("DepressionDepth", "mm", 0, 3)], ["TEST_ONLY-unstable"], "TEST_ONLY policy fixture");
        var draft = await policies.ExecuteAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            "create", null, definition, null, Guid.NewGuid().ToString(), null), default);
        Assert.Equal(201, draft.Status);
        var published = await policies.ExecuteAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            "publish", draft.Value!.Id, null, "TEST_ONLY publish", Guid.NewGuid().ToString(), draft.Value.Version), default);
        Assert.Equal(201, published.Status);
        var policyId = published.Value!.Id;
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().Include(row => row.Measurements)
            .SingleAsync(row => row.Id == policyId);
        var repairs = new RepairWorkflowRepository(db, new IdempotencyOperationService(db), TimeProvider.System);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(row => row.Id == source.Defect)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync());
        var created = await repairs.CreatePackageAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            new(source.Defect, defectVersion, [new("FORMAL_REPAIR", true,
                new(source.Road, source.Route, source.Set, null, null, 1, 2, 0, 1), "TEST_ONLY repair")], "TEST_ONLY package"),
            Guid.NewGuid().ToString(), defectVersion), default);
        Assert.Equal(201, created.Status);
        var package = await db.Set<RepairPackage>().Include(row => row.Obligations)
            .SingleAsync(row => row.Id == Assert.IsType<RepairPackageFact>(created.Value).Id);
        var proposed = await repairs.ProposeItemAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            package.Id, new(package.Obligations[0].Id, "FAST_TRACK", "TEST_ONLY conditional plan",
                definition.ChecklistVersion, "TEST_ONLY proposal"), Guid.NewGuid().ToString(), created.Version!), default);
        Assert.Equal(201, proposed.Status);
        var itemId = Assert.IsType<RepairItemFact>(proposed.Value).Id;
        var assigned = await repairs.AssignItemAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            package.Id, itemId, new(new(source.Defect, defectVersion, null, "REPORTER", source.Route, source.Set,
                null, null, "POST_REPAIR", 1, "{}", null, source.Crew, DateTimeOffset.UtcNow.AddDays(2)),
                policyId, "TEST_ONLY conditional assignment"), Guid.NewGuid().ToString(), proposed.Version!), default);
        Assert.Equal(201, assigned.Status);
        var task = Assert.IsType<RepairTaskBindingFact>(assigned.Value);
        var binding = await db.Set<RepairFieldTaskBinding>().AsNoTracking().SingleAsync(row => row.ItemId == itemId);
        Assert.Equal(policyId, binding.PolicyRevisionId);
        var expectedPolicyHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            policy.Id,
            policy.ProjectId,
            policy.Revision,
            policy.DefectTypeCode,
            policy.ChecklistVersion,
            policy.PublishedAt,
            policy.PublishedBy,
            measurements = policy.Measurements.OrderBy(row => row.Code, StringComparer.Ordinal).ToArray(),
            stopConditions = policy.StopConditions.Order(StringComparer.Ordinal).ToArray()
        }, Json))).ToLowerInvariant();
        Assert.Equal(expectedPolicyHash, binding.PolicyContentHash);
        var deviceId = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(source.Crew, deviceId.ToString("D"));
        var registration = OfflineDeviceRegistration.Register(Guid.NewGuid(), source.Project, source.Crew, deviceId,
            1, UserRoleCode.RepairCrew, keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey,
            DateTimeOffset.UtcNow);
        db.Add(registration); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var validator = new OfflineAdmissionValidator(db, TimeProvider.System);
        var field = new FieldInspectionWorkflowRepository(db, new IdempotencyOperationService(db), TimeProvider.System,
            validator, validator);
        var offline = new OfflineWorkflowRepository(db, TimeProvider.System, field, validator, repairs);
        var guard = new ProjectScopeGuard(new ProjectMembershipReadModel(db), TimeProvider.System);
        async Task<bool> Current(CancellationToken token) =>
            await guard.AuthorizeAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, token) is not null;
        var captured = await offline.ExecuteAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project,
            "snapshot-create", new OfflineSnapshotData(registration.Id, task.TaskId), null,
            Guid.NewGuid().ToString(), null), OfflineContractMapping.RepositoryAlgorithms, Current, default);
        Assert.Equal(201, captured.Status);
        var id = JsonSerializer.SerializeToElement(captured.Value, Json).GetProperty("id").GetGuid();
        var persisted = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(row => row.Id == id);
        Assert.Equal(binding.AssignmentId, persisted.AssignmentId);
        Assert.Equal(source.Crew, persisted.OriginalActorId);
        var persistedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(persisted.SnapshotJson))).ToLowerInvariant();
        Assert.Equal(persistedHash, persisted.ContentHash);
        using var payload = JsonDocument.Parse(persisted.SnapshotJson);
        Assert.False(payload.RootElement.TryGetProperty("fastTrackOfflineAuthority", out _));
        var repair = payload.RootElement.GetProperty("repair");
        Assert.Equal(itemId, repair.GetProperty("itemId").GetGuid());
        Assert.Equal(binding.PolicyRevisionId, repair.GetProperty("policyRevisionId").GetGuid());
        Assert.Equal(expectedPolicyHash, repair.GetProperty("policyContentHash").GetString());
        var body = repair.GetProperty("policy");
        Assert.Equal(policyId, body.GetProperty("id").GetGuid());
        Assert.Equal(policy.Revision, body.GetProperty("revision").GetInt32());
        Assert.Equal(defect.DefectTypeCode, body.GetProperty("defectTypeCode").GetString());
        Assert.Equal(definition.ChecklistVersion, body.GetProperty("checklistVersion").GetString());
        var rule = Assert.Single(body.GetProperty("measurements").EnumerateArray());
        Assert.Equal("DepressionDepth", rule.GetProperty("code").GetString());
        Assert.Equal("mm", rule.GetProperty("unit").GetString());
        Assert.Equal(3m, rule.GetProperty("maximum").GetDecimal());
        Assert.Equal("TEST_ONLY-unstable", Assert.Single(body.GetProperty("stopConditions").EnumerateArray()).GetString());
        Assert.Equal("UNKNOWN_OWNER_MAPPING", repair.GetProperty("eligibility").GetString());
        var notExecutable = await offline.ExecuteAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project,
            "snapshot-create", new OfflineSnapshotData(registration.Id, task.TaskId, PrepareFastTrackOffline: true), null,
            Guid.NewGuid().ToString(), null), OfflineContractMapping.RepositoryAlgorithms, Current, default);
        Assert.Equal(409, notExecutable.Status);
        Assert.Equal("fast_track_offline_coverage_unavailable", notExecutable.Code);
        Assert.Equal(1, await db.Set<OfflineTaskSnapshot>().CountAsync(row => row.TaskId == task.TaskId));

        // This synthetic local fixture exercises the real source checks without using production data.
        var now = DateTimeOffset.UtcNow;
        var file = StoredFile.Create(Guid.NewGuid(), "private/p1-coverage/" + Guid.NewGuid(), "coverage.pdf",
            "application/pdf", 4, new string('e', 64), source.Supervisor, now, null);
        var upload = UploadSession.Create(Guid.NewGuid(), file.Id, source.Supervisor, file.StorageUri,
            "HANDOVER_DOCUMENT", file.MimeType, 4, file.Checksum, 8388608, now.AddHours(24));
        upload.StartUploading("fixture", now);
        db.AddRange(file, upload, FileScope.Create(Guid.NewGuid(), file.Id, source.Project, source.Project,
            source.Supervisor, upload.Purpose, now));
        await db.SaveChangesAsync();
        upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now);
        await db.SaveChangesAsync();
        upload.MarkVerified();
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var handover = HandoverDocument.Create(Guid.NewGuid(), source.Project, Guid.NewGuid().ToString(), day.AddDays(-2),
            source.Supervisor, file.Id, "fixture acceptance");
        var warranty = Warranty.Create(Guid.NewGuid(), source.Project, source.Road, handover.Id, day.AddDays(-2),
            day.AddDays(-1), day.AddDays(30), null, WarrantyScope.RoadSection, "fixture coverage", file.Id, WarrantyStatus.Active);
        db.AddRange(handover, warranty);
        await db.SaveChangesAsync();
        var coverage = new RoadCoverageRepository(db, TimeProvider.System);
        var coverageRead = (await coverage.ReadAsync(source.Supervisor, UserRoleCode.Supervisor, source.Project, default)).Value!;
        var coverageUntil = now.AddHours(coverageHours);
        var confirmed = await coverage.ConfirmAsync(new(source.Supervisor, UserRoleCode.Supervisor, source.Project,
            new(binding.ObligationId, coverageRead.Scopes.Single(row => row.ObligationId == binding.ObligationId).ScopeHash,
                handover.Id, coverageRead.Sources.Single(row => row.Id == handover.Id).Version, "WARRANTY", warranty.Id,
                coverageRead.Sources.Single(row => row.Id == warranty.Id).Version, now.AddHours(-1), coverageUntil,
                "REAL_SOURCE", "fixture source-linked confirmation"), Guid.NewGuid().ToString(), coverageRead.Version), default);
        Assert.Equal(201, confirmed.Status);

        var admission = new FieldAdmissionContext(source.Crew, UserRoleCode.RepairCrew, source.Crew, "DIRECT", true);
        async Task<string> TaskVersion() => Convert.ToBase64String(await db.FieldInspectionTasks.AsNoTracking()
            .Where(row => row.Id == task.TaskId).Select(row => row.RowVersion).SingleAsync());
        var accepted = await field.ExecuteAsync(new(source.Project, task.TaskId, "accept", new FieldTaskActionInputFact("accept"),
            Guid.NewGuid().ToString(), await TaskVersion(), admission), Current, default);
        Assert.True(accepted.Status == 201, $"{accepted.Status}: {accepted.Code}");
        Guid? existingFieldStartId = null;
        if (startedOnline)
        {
            var started = await field.ExecuteAsync(new(source.Project, task.TaskId, "start",
                new FieldStartInputFact(Guid.NewGuid(), DateTimeOffset.UtcNow), Guid.NewGuid().ToString(), await TaskVersion(), admission),
                Current, default);
            Assert.True(started.Status == 201, $"{started.Status}: {started.Code}");
            existingFieldStartId = await db.Set<FieldTaskStartOrigin>().Where(row => row.TaskId == task.TaskId)
                .Select(row => row.Id).SingleAsync();
            var expiry = await db.Set<RepairExecutionAuthorization>().Where(row => row.Id == binding.AuthorizationId)
                .Select(row => row.ExpiresAt).SingleAsync();
            Assert.True(expiry < coverageUntil);
        }

        var optIn = new OfflineWorkflowCommand(source.Crew, UserRoleCode.RepairCrew, source.Project, "snapshot-create",
            new OfflineSnapshotData(registration.Id, task.TaskId, PrepareFastTrackOffline: true), null, Guid.NewGuid().ToString(), null);
        var issued = await offline.ExecuteAsync(optIn, OfflineContractMapping.RepositoryAlgorithms, Current, default);
        Assert.Equal(201, issued.Status);
        var prepared = JsonSerializer.SerializeToElement(issued.Value, Json);
        var grant = prepared.GetProperty("snapshot").GetProperty("fastTrackOfflineAuthority");
        Assert.Equal(binding.AssignmentId, grant.GetProperty("assignmentId").GetGuid());
        Assert.Equal(registration.Id, grant.GetProperty("deviceRegistrationId").GetGuid());
        Assert.Equal(expectedPolicyHash, grant.GetProperty("policyContentHash").GetString());
        Assert.Equal(coverageUntil, grant.GetProperty("executionExpiresAt").GetDateTimeOffset());
        Assert.False(grant.TryGetProperty("syncDueAt", out _));
        var taskDueAt = await db.FieldInspectionTasks.Where(row => row.Id == task.TaskId).Select(row => row.DueAt).SingleAsync();
        Assert.Equal(taskDueAt, grant.GetProperty("taskDueAt").GetDateTimeOffset());
        var sameKey = await offline.ExecuteAsync(optIn, OfflineContractMapping.RepositoryAlgorithms, Current, default);
        Assert.Equal(200, sameKey.Status);
        Assert.Equal(prepared.GetRawText(), JsonSerializer.SerializeToElement(sameKey.Value, Json).GetRawText());
        var freshKey = await offline.ExecuteAsync(optIn with { Key = Guid.NewGuid().ToString() },
            OfflineContractMapping.RepositoryAlgorithms, Current, default);
        Assert.Equal(201, freshKey.Status);
        Assert.Equal(prepared.GetRawText(), JsonSerializer.SerializeToElement(freshKey.Value, Json).GetRawText());

        var otherDeviceId = Guid.NewGuid();
        using var otherKeys = OfflineDeviceKeys.Generate(source.Crew, otherDeviceId.ToString("D"));
        var otherDevice = OfflineDeviceRegistration.Register(Guid.NewGuid(), source.Project, source.Crew, otherDeviceId, 1,
            UserRoleCode.RepairCrew, otherKeys.PublicKeys.EncryptionPublicKey, otherKeys.PublicKeys.SigningPublicKey, now);
        db.Add(otherDevice);
        await db.SaveChangesAsync();
        var duplicate = await offline.ExecuteAsync(optIn with
        {
            Input = new OfflineSnapshotData(otherDevice.Id, task.TaskId, PrepareFastTrackOffline: true),
            Key = Guid.NewGuid().ToString()
        }, OfflineContractMapping.RepositoryAlgorithms, Current, default);
        Assert.Equal(409, duplicate.Status);
        Assert.Equal("fast_track_offline_authority_device_conflict", duplicate.Code);
        Assert.Equal(2, await db.Set<OfflineTaskSnapshot>().CountAsync(row => row.TaskId == task.TaskId));
        Assert.False(await db.Set<RepairExecutionStart>().AnyAsync(row => row.ItemId == itemId));
        Assert.Equal(startedOnline, await db.Set<DeadlineClock>().AnyAsync(row => row.TargetId == itemId
            && row.Kind == DeadlineClockKind.FastTrackExecution));
        var read = new OfflineWorkflowCommand(source.Crew, UserRoleCode.RepairCrew, source.Project,
            "snapshot-get", null, id, null, null);
        var downloaded = await offline.ExecuteAsync(read, OfflineContractMapping.RepositoryAlgorithms, Current, default);
        Assert.Equal(200, downloaded.Status);
        var view = JsonSerializer.SerializeToElement(downloaded.Value, Json);
        Assert.Equal(persisted.ContentHash, view.GetProperty("contentHash").GetString());
        Assert.Equal(expectedPolicyHash, view.GetProperty("snapshot").GetProperty("repair")
            .GetProperty("policyContentHash").GetString());
        async Task<bool> CurrentPm(CancellationToken token) =>
            await guard.AuthorizeAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, token) is not null;
        Assert.Equal(403, (await offline.ExecuteAsync(read with { ActorId = source.Pm, Role = UserRoleCode.ProjectManager },
            OfflineContractMapping.RepositoryAlgorithms, CurrentPm, default)).Status);
        await CompleteOfflineRepairAsync(db, source, package.Id, binding, registration, keys, prepared, Current, syncDelayHours, existingFieldStartId);
        (await db.FieldInspectionAssignments.SingleAsync(row => row.Id == binding.AssignmentId))
            .End(DateTimeOffset.UtcNow, "TEST_ONLY stale assignment");
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal(403, (await offline.ExecuteAsync(read, OfflineContractMapping.RepositoryAlgorithms, Current, default)).Status);
    }

    private static async Task CompleteOfflineRepairAsync(RoadGuardDbContext db, H4GenuineRepairSource.Source source,
        Guid packageId, RepairFieldTaskBinding binding, OfflineDeviceRegistration device, OfflineDeviceKeys keys,
        JsonElement snapshot, Func<CancellationToken, Task<bool>> current, int syncDelayHours, Guid? existingFieldStartId)
    {
        var grant = snapshot.GetProperty("snapshot").GetProperty("fastTrackOfflineAuthority");
        var issuedAt = grant.GetProperty("issuedAt").GetDateTimeOffset();
        // The online field start has a legacy +24h expiry. The prepared authority still permits this later start.
        var clock = new JourneyClock(existingFieldStartId is null ? issuedAt.AddMinutes(1) : issuedAt.AddHours(25));
        var validator = new OfflineAdmissionValidator(db, clock);
        var field = new FieldInspectionWorkflowRepository(db, new IdempotencyOperationService(db), clock, validator, validator);
        var repairs = new RepairWorkflowRepository(db, new IdempotencyOperationService(db), clock);
        var offline = new OfflineWorkflowRepository(db, clock, field, validator, repairs);
        Task<OfflineWorkflowFact> Run(string action, object input, string? key = null) =>
            offline.ExecuteAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, action,
                OfflineContractMapping.ToData(action, input), null, key ?? Guid.NewGuid().ToString(), null),
                OfflineContractMapping.RepositoryAlgorithms, current, default);

        var issued = await Run("time-anchor-create", new OfflineTimeAnchorInput(device.Id, 0, "MILLISECONDS", "ANDROID_BOOT_COUNT", "7"));
        Assert.Equal(201, issued.Status);
        var anchor = JsonSerializer.SerializeToElement(issued.Value, Json).Deserialize<OfflineTimeAnchor>(Json)!;
        OfflineTimeObservation Observation(int minutes) => new(anchor.Id, anchor.Version, "MILLISECONDS", 0,
            minutes * 60_000L, "ANDROID_BOOT_COUNT", "7", OriginalExchangeObserved: true);

        var fieldStartId = existingFieldStartId ?? Guid.NewGuid();
        var assessmentId = Guid.NewGuid();
        var executionStartId = Guid.NewGuid();
        var finishId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var checksum = new string('c', 64);
        var before = new FieldEvidenceDeclaration(Guid.NewGuid(), null, "BEFORE", checksum,
            "image/jpeg", anchor.ServerIssuedAt.AddMinutes(2), "PRE_REPAIR_CAPTURE", 4);
        var after = new FieldEvidenceDeclaration(Guid.NewGuid(), null, "AFTER", checksum,
            "image/jpeg", anchor.ServerIssuedAt.AddMinutes(11), "POST_REPAIR_CAPTURE", 4);
        var position = new FieldPositionProofInput("POSITION_CHECKLIST", "ROUTE_CHAINAGE_MARKINGS_CONFIRMED",
            null, null, ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1);
        var measurement = new FieldMeasurementInput("depth", "DepressionDepth", 1, "KNOWN", null,
            "LENGTH", "mm", null, null, "on road", "gauge", "measurement");
        var assessment = new RepairMeasurementAssessmentInput(assessmentId, fieldStartId, [measurement], [before],
            position, device.DeviceId, new Dictionary<string, bool?> { ["TEST_ONLY-unstable"] = false });
        var start = new RepairExecutionStartInput(executionStartId, fieldStartId, anchor.ServerIssuedAt.AddMinutes(3),
            assessmentId, device.DeviceId);
        var finish = new RepairExecutionFinishInput(finishId, executionStartId, anchor.ServerIssuedAt.AddMinutes(10),
            device.DeviceId);
        var report = new FieldSubmissionInput(reportId, fieldStartId, null, [measurement], [after], position,
            "REPAIR_CLAIM", true, null, device.DeviceId);

        OfflineOperationInput Operation(Guid id, string kind, params Guid[] dependencies) => new(1, id, id, kind,
            source.Crew, device.DeviceId, snapshot.GetProperty("id").GetGuid(), binding.TaskId, binding.AssignmentId,
            snapshot.GetProperty("taskVersion").GetString()!, new string('0', 64), dependencies, null);
        var fieldStart = Operation(fieldStartId, "FIELD_START") with
        {
            FieldStart = new(fieldStartId, anchor.ServerIssuedAt.AddMinutes(1), device.DeviceId)
        };
        var captureReport = Operation(reportId, "FIELD_SUBMISSION", finishId) with { FieldSubmission = report };
        OfflineOperationInput WithFieldHash(OfflineOperationInput operation) =>
            operation with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(operation) };
        OfflineOperationInput[] operations = [
            Operation(assessmentId, "REPAIR_ASSESSMENT", existingFieldStartId is null ? [fieldStartId] : []) with
            {
                Repair = new(binding.ItemId, "assessment", Assessment: assessment),
                CorePayloadHash = RepairCoreHash.Assessment(binding.TaskId, binding.ItemId, source.Crew, assessment)
            },
            Operation(executionStartId, "REPAIR_EXECUTION_START", assessmentId) with
            {
                SchemaVersion = 2, TimeObservation = Observation(3),
                Repair = new(binding.ItemId, "execution-start", Start: start),
                CorePayloadHash = RepairCoreHash.ExecutionStart(binding.TaskId, binding.ItemId, source.Crew, start)
            },
            Operation(finishId, "REPAIR_EXECUTION_FINISH", executionStartId) with
            {
                SchemaVersion = 2, TimeObservation = Observation(10), ClaimedFinishedAt = finish.ClaimedAt,
                Repair = new(binding.ItemId, "execution-finish", Finish: finish),
                CorePayloadHash = RepairCoreHash.ExecutionFinish(binding.TaskId, binding.ItemId, source.Crew, finish)
            },
            WithFieldHash(captureReport)
        ];
        if (existingFieldStartId is null)
            operations = [WithFieldHash(fieldStart), .. operations];

        var batchId = Guid.NewGuid();
        var manifest = OfflineWorkflowEngine.CanonicalManifest(source.Project, batchId, device.Id,
            operations.Select(OfflineWorkflowEngine.Describe).ToArray());
        var batch = new OfflineSignedBatchInput(batchId, device.Id, operations,
            OfflinePackageAuthentication.SignClaim(manifest, keys));
        var executionExpiresAt = grant.GetProperty("executionExpiresAt").GetDateTimeOffset();
        Assert.True(finish.ClaimedAt < executionExpiresAt);
        // Natural coverage expiry closes the execution window, while the already performed
        // work may still be synchronized and reviewed within the separate intake rules.
        clock.Now = executionExpiresAt.AddHours(syncDelayHours);
        var staged = await Run("sync", batch);
        Assert.True(staged.Status == 200, $"{staged.Status}: {staged.Code}");
        var pending = Assert.IsType<OfflineBatchFact>(staged.Value);
        Assert.Equal(operations.Length, pending.Items.Length);
        Assert.All(pending.Items, item => Assert.False(item.DurableAcknowledgment));
        Assert.NotNull(pending.FastTrackOfflineIntake);
        Assert.Equal(clock.Now, pending.FastTrackOfflineIntake.AdmittedAt);
        Assert.Null(pending.FastTrackOfflineIntake.SyncDueAt);
        Assert.Equal(clock.Now.AddHours(24), pending.FastTrackOfflineIntake.EvidenceDueAt);
        Assert.False(await db.Set<RepairExecutionStart>().AnyAsync(row => row.ItemId == binding.ItemId));

        var uploads = new UploadPersistenceService(db, new IdempotencyOperationService(db),
            new H5OfflineRepairSqlTests.VerifiedStorage(checksum), Options.Create(new UploadSessionOptions()), clock, validator);
        foreach (var (origin, declaration) in new[] { (assessmentId, before), (reportId, after) })
        {
            var admission = pending.Items.Single(item => item.OriginId == origin).Admission;
            Assert.NotNull(admission);
            var upload = new UploadCreatePersistenceRequest(source.Crew, source.Project, binding.TaskId,
                declaration.Purpose, "fixture.jpg", declaration.MediaType, 4, checksum, 8388608, clock.Now.AddHours(24),
                Guid.NewGuid().ToString(), new string('d', 64), origin);
            var created = await uploads.CreateOfflineAsync(new(source.Project, binding.TaskId, admission.Id,
                declaration.CaptureOriginId, source.Crew, UserRoleCode.RepairCrew, upload));
            Assert.Equal(UploadPersistenceStatus.Success, created.Status);
            Assert.NotNull(created.Session);
            Assert.Equal(UploadPersistenceStatus.Success, (await uploads.GetPartUrlsAsync(source.Crew, source.Project,
                created.Session.Id, [1], Guid.NewGuid().ToString(), new string('e', 64), clock.Now, clock.Now.AddMinutes(10))).Status);
            var session = await uploads.GetSessionAsync(created.Session.Id);
            Assert.NotNull(session);
            Assert.Equal(UploadPersistenceStatus.Success, (await uploads.CompleteAsync(new(source.Crew, source.Project,
                session.Id, session.Version, [new CompletedStoragePart(1, "part-etag")], checksum,
                Guid.NewGuid().ToString(), new string('f', 64), null))).Status);
            Assert.Equal(UploadPersistenceStatus.Success, await uploads.VerifyNextAsync());
        }

        var synced = await Run("sync", batch);
        Assert.True(synced.Status == 200, $"{synced.Status}: {synced.Code}");
        var applied = Assert.IsType<OfflineBatchFact>(synced.Value);
        Assert.All(applied.Items, item =>
            Assert.True(item.DurableAcknowledgment, $"{item.Kind}: {item.State}, {item.Code}"));
        var syncedWire = Assert.IsType<OfflineBatchResult>(OfflineContractMapping.ToWire(synced).Value);
        var reportOutcome = Assert.IsType<JsonElement>(syncedWire.Items.Single(item => item.OriginId == reportId).Outcome);
        var submissionId = reportOutcome.GetProperty("id").GetGuid();
        var submissionHash = reportOutcome.GetProperty("contentHash").GetString();
        Assert.Equal(reportId, submissionId);
        Assert.NotNull(submissionHash);

        clock.Now = clock.Now.AddMinutes(5);
        var replay = await Run("sync", batch);
        Assert.True(replay.Status == 200, $"{replay.Status}: {replay.Code}");
        Assert.Equal(JsonSerializer.Serialize(syncedWire, Json),
            JsonSerializer.Serialize(Assert.IsType<OfflineBatchResult>(OfflineContractMapping.ToWire(replay).Value), Json));
        Assert.Equal(operations.Length, await db.Set<OfflineOperationResult>().CountAsync(row => row.BatchId == applied.BatchId && row.DurableAck));
        var submission = await db.Set<FieldInspectionSubmission>().AsNoTracking().SingleAsync(row => row.Id == submissionId);
        Assert.Equal(submission.ContentHash, submissionHash);
        string[] expectedMissingReasons = existingFieldStartId is null
            ? ["AFTER_ATTEMPT_BINDING_UNAVAILABLE", "AFTER_CAPTURE_PROVENANCE_INSUFFICIENT"]
            : ["AFTER_ATTEMPT_BINDING_UNAVAILABLE"];
        Assert.Equal(expectedMissingReasons, JsonSerializer.Deserialize<string[]>(submission.MissingReasonsJson, Json));
        var view = await field.ExecuteAsync(new(source.Project, binding.TaskId, "get", null, null, null,
            new(source.Crew, UserRoleCode.RepairCrew, source.Crew, "DIRECT", true)), current, default);
        Assert.True(view.Status == 200, $"{view.Status}: {view.Code}");
        var task = Assert.IsType<FieldTaskViewFact>(view.Value);
        Assert.NotNull(task.RepairContext);
        var intake = await repairs.SubmitAttemptAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project,
            packageId, binding.ItemId, binding.TaskId, new(submissionId, submissionHash, finishId),
            Guid.NewGuid().ToString(), task.RepairContext.ItemVersion), default);
        Assert.True(intake.Status == 201, $"{intake.Status}: {intake.Code}");
        var evidenceLinks = await db.Set<FieldInspectionEvidenceLink>().AsNoTracking()
            .Where(row => row.SubmissionId == submissionId).ToArrayAsync();
        var afterLink = Assert.Single(evidenceLinks);
        Assert.Equal(after.CaptureOriginId, afterLink.CaptureOriginId);
        Assert.NotNull(afterLink.FileId);
        var assessmentEvidence = await db.Set<RepairMeasurementAssessment>().AsNoTracking()
            .Where(row => row.Id == assessmentId).SelectMany(row => row.Evidence).ToArrayAsync();
        var beforeLink = Assert.Single(assessmentEvidence);
        Assert.Equal(before.CaptureOriginId, beforeLink.CaptureOriginId);
        Assert.NotNull(beforeLink.FileId);
        Assert.Equal(RepairItemState.Submitted, (await db.RepairItems.AsNoTracking()
            .SingleAsync(item => item.Id == binding.ItemId)).State);
        var pmView = await repairs.ReadItemAsync(source.Pm, UserRoleCode.ProjectManager, source.Project,
            packageId, binding.ItemId, false, default);
        Assert.Equal(200, pmView.Status);
        var fastTrack = Assert.IsType<RepairItemFact>(pmView.Value).ExecutionTime?.FastTrack;
        Assert.NotNull(fastTrack);
        Assert.True(fastTrack.ReconciledReview?.Eligible);
        Assert.NotNull(fastTrack.OfflineAuthority);
        Assert.Null(fastTrack.OfflineAuthority.SyncDueAt);
        var taskDueAt = grant.GetProperty("taskDueAt").GetDateTimeOffset();
        Assert.Equal(taskDueAt, fastTrack.OfflineAuthority.TaskDueAt);
        Assert.Equal(executionExpiresAt.AddHours(syncDelayHours) > taskDueAt, fastTrack.OfflineAuthority.SyncLate);
        Assert.False(fastTrack.TimeReconciliation!.OriginalTimeVerified);
        var supView = await repairs.ReadItemAsync(source.Supervisor, UserRoleCode.Supervisor, source.Project,
            packageId, binding.ItemId, false, default);
        Assert.Equal(200, supView.Status);
        Assert.Equal(fastTrack.OfflineAuthority.SyncLate,
            Assert.IsType<RepairItemFact>(supView.Value).ExecutionTime?.FastTrack?.OfflineAuthority?.SyncLate);
        Assert.Equal(beforeLink.FileId, Assert.Single(fastTrack.OfflineAuthority.BeforeEvidence).FileId);
        Assert.Equal(afterLink.FileId, Assert.Single(fastTrack.OfflineAuthority.AfterEvidence).FileId);
        foreach (var fileId in new[] { beforeLink.FileId!.Value, afterLink.FileId!.Value })
        {
            var photo = await repairs.ReadSourceTaskAsync(source.Pm, UserRoleCode.ProjectManager, source.Project,
                packageId, binding.ItemId, binding.TaskId, "evidence", fileId, default);
            Assert.Equal(200, photo.Status);
            var media = Assert.IsType<FieldTaskEvidenceFile>(photo.Value);
            Assert.Equal(fileId, media.FileId);
            Assert.Equal("VERIFIED", media.State);
            Assert.Equal(media.Checksum, photo.Version);
            Assert.False(string.IsNullOrWhiteSpace(media.ObjectKey));
        }
        var missingPhoto = await repairs.ReadSourceTaskAsync(source.Pm, UserRoleCode.ProjectManager, source.Project,
            packageId, binding.ItemId, binding.TaskId, "evidence", Guid.NewGuid(), default);
        Assert.Equal(404, missingPhoto.Status);
        var wrongTask = await repairs.ReadSourceTaskAsync(source.Pm, UserRoleCode.ProjectManager, source.Project,
            packageId, binding.ItemId, Guid.NewGuid(), "evidence", beforeLink.FileId, default);
        Assert.Equal(404, wrongTask.Status);
        var crewPhoto = await repairs.ReadSourceTaskAsync(binding.CrewId, UserRoleCode.RepairCrew, source.Project,
            packageId, binding.ItemId, binding.TaskId, "evidence", beforeLink.FileId, default);
        Assert.Equal(403, crewPhoto.Status);
        var pmReview = await repairs.ReviewAttemptAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            packageId, binding.ItemId, binding.TaskId, new(submissionId, "ACCEPT", "Reviewed complete signed photos and timing",
                FastTrackOfflineAcceptance: new(FastTrackOfflineAcceptance.ReconciledPolicy, true, true, true, true, true)),
            Guid.NewGuid().ToString(), pmView.Version!), default);
        Assert.True(pmReview.Status == 201, $"{pmReview.Status}: {pmReview.Code}");
        var review = await db.Set<RepairAttemptReview>().AsNoTracking().SingleAsync(row => row.SubmissionId == submissionId);
        Assert.Equal("ACCEPT", review.Decision);
        Assert.True(review.EvidenceSufficient);
        Assert.Equal(RepairItemState.Reviewed, (await db.RepairItems.AsNoTracking()
            .SingleAsync(item => item.Id == binding.ItemId)).State);
        var reviewedBefore = await repairs.ReadSourceTaskAsync(source.Pm, UserRoleCode.ProjectManager, source.Project,
            packageId, binding.ItemId, binding.TaskId, "evidence", beforeLink.FileId, default);
        Assert.Equal(200, reviewedBefore.Status);
    }

    private sealed class JourneyClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
