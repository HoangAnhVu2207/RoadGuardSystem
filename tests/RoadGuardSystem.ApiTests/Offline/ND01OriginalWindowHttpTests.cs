using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.TestFixtures;
using Xunit;
using Xunit.Abstractions;

namespace RoadGuardSystem.ApiTests.Offline;

[Collection(AuthenticationApiFixture.Name)]
public sealed partial class ND01OriginalWindowHttpTests(ITestOutputHelper output) : IAsyncLifetime
{
    // Direct fixture admissions must not contend with hosted workers from other shared-database scenarios.
    private readonly AuthenticationSqlServerFixture fixture = new();
    public Task InitializeAsync() => fixture.InitializeAsync();
    public Task DisposeAsync() => fixture.DisposeAsync();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ActualBearerSignedSyncCommitsEligibleOriginalWindowFtExactlyOnce(bool recreateHost) => Run(recreateHost);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HybridAcceptsButFullSignedExecutionRetainsUnverifiedTime(bool fullSigned) => Run(false, fullSigned);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LocationWarningAllowsFastTrackReworkAndCrewResubmission(bool signedExecution)
        => Run(false, signedExecution, locationRework: true);

    [Theory]
    [InlineData("ONLINE_SIGNED")]
    [InlineData("SIGNED_ONLINE")]
    [InlineData("SIGNED_SIGNED_LATE_FINISH")]
    [InlineData("ONLINE_SIGNED_LATE_FINISH")]
    public Task ReconciledEvidenceReviewHandlesMixedAndDelayedFinishWithoutInventingTime(string scenario) => Run(false, true, scenario);

    [Theory]
    [InlineData("ACCEPT_RESULT")]
    [InlineData("REJECT")]
    [InlineData("PENDING_BEFORE")]
    [InlineData("PENDING_BEFORE_RESTART_WRONG_BYTES")]
    [InlineData("PENDING_BEFORE_RESTART_REVOKED")]
    [InlineData("PENDING_BEFORE_INELIGIBLE")]
    [InlineData("PENDING_BEFORE_POLICY_REVOKED")]
    [InlineData("PENDING_BEFORE_DEVICE_REVOKED")]
    public Task LateSignedStartClaimHasSeparateAuditedResultDispositionWithoutRetroactiveExecution(string decision)
        => Run(false, scenario: "LATE_CLAIM_" + decision);

    [Fact]
    public Task RestartedBeforeUploadCommitsTheUnchangedSignedBatchWithinTheOriginalWindow()
        => Run(false, scenario: "LATE_CLAIM_PENDING_BEFORE_RESTART_WITHIN_WINDOW");

    private async Task Run(bool recreateHost, bool? fullSigned = null, string? scenario = null, bool locationRework = false)
    {
        var pm = await fixture.CreateUserAsync("nd01-pm-" + Guid.NewGuid(), "Current1!", UserRoleCode.ProjectManager);
        var crew = await fixture.CreateUserAsync("nd01-crew-" + Guid.NewGuid(), "Current1!", UserRoleCode.RepairCrew);
        var supervisor = await fixture.CreateUserAsync("nd01-sup-" + Guid.NewGuid(), "Current1!", UserRoleCode.Supervisor);
        var reporter = await fixture.CreateUserAsync("nd01-reporter-" + Guid.NewGuid(), "Current1!", UserRoleCode.Reporter);
        var source = await new H5OfflinePositiveHttpTests(fixture).SeedAsync(pm.Id, crew.Id, supervisor.Id, reporter.Id);
        await using var minio = await OwnedWebMinio.StartAsync(createBucket: true);
        var workClock = new ExecutionTestClock();
        using var logs = new InMemoryLogProvider();
        var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString,
            loggerProvider: logs, allowExternalStorage: true, configureTestServices: services =>
            {
                minio.Configure(services);
                services.PostConfigure<RoadGuardSystem.Repositories.Options.UploadSessionOptions>(
                    options => options.OfflineMultipartRestartEnabled = true);
                if (scenario?.EndsWith("LATE_FINISH", StringComparison.Ordinal) != true && scenario?.StartsWith("LATE_CLAIM_", StringComparison.Ordinal) != true) return;
                services.RemoveAll<IRepairLateClaimRepository>();
                services.AddScoped<IRepairLateClaimRepository>(p => ActivatorUtilities.CreateInstance<RoadGuardSystem.Repositories.Implementations.Repairs.RepairLateClaimRepository>(p, workClock));
                services.RemoveAll<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>();
                services.AddScoped(p => ActivatorUtilities.CreateInstance<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>(p, workClock));
                services.RemoveAll<RoadGuardSystem.Repositories.Implementations.Offline.OfflineAdmissionValidator>();
                services.AddScoped(p => ActivatorUtilities.CreateInstance<RoadGuardSystem.Repositories.Implementations.Offline.OfflineAdmissionValidator>(p, workClock));
                services.RemoveAll<RoadGuardSystem.Repositories.Inspections.IFieldInspectionWorkflowRepository>();
                services.AddScoped<RoadGuardSystem.Repositories.Inspections.IFieldInspectionWorkflowRepository>(p =>
                    ActivatorUtilities.CreateInstance<RoadGuardSystem.Repositories.Implementations.Inspections.FieldInspectionWorkflowRepository>(p, workClock));
                services.RemoveAll<RoadGuardSystem.Repositories.Offline.IOfflineWorkflowRepository>();
                services.AddScoped<RoadGuardSystem.Repositories.Offline.IOfflineWorkflowRepository>(p =>
                    ActivatorUtilities.CreateInstance<RoadGuardSystem.Repositories.Implementations.Offline.OfflineWorkflowRepository>(p, workClock));
            });
        using var producer = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await using var db = fixture.CreateDbContext();
        if (locationRework)
        {
            var defect = await db.Defects.SingleAsync(row => row.Id == source.Defect);
            db.Entry(defect).Property(row => row.Geometry).CurrentValue = new NetTopologySuite.Geometries.Point(500000, 0) { SRID = 32648 };
            await db.SaveChangesAsync();
        }
        var road = await db.RoadSectionVersions.Where(row => row.Id == source.Route).Select(row => row.RoadSectionId).SingleAsync();
        ND01OriginalWindowFixture.State state;
        try
        {
            state = await ND01OriginalWindowFixture.Prepare(db,
                new(pm.Id, crew.Id, supervisor.Id, source.Project, road, source.Route, source.Set, source.Defect),
                verifiedFile: UploadVerified, confirmCoverage: ConfirmCoverage);
        }
        catch
        {
            try { output.WriteLine(await fixture.ReadDeadlockDiagnosticsAsync()); }
            catch (Exception diagnosticsError) { output.WriteLine($"Deadlock diagnostics unavailable: {diagnosticsError.GetType().Name}"); }
            await factory.DisposeAsync();
            throw;
        }
        using var keys = state.Keys;
        var route = $"/api/v1/projects/{source.Project}/offline/sync";
        try
        {
            if (scenario?.StartsWith("LATE_CLAIM_", StringComparison.Ordinal) == true)
            {
                try
                {
                    await LateClaimJourney(factory, db, state, crew.UserName!, pm.UserName!, supervisor.UserName!, reporter.UserName!, UploadVerified,
                        workClock, scenario["LATE_CLAIM_".Length..]);
                }
                catch
                {
                    foreach (var entry in logs.CombinedEntries.Split(Environment.NewLine)
                        .Where(line => line.Contains("Exception", StringComparison.Ordinal)))
                        output.WriteLine(entry);
                    throw;
                }
                return;
            }
            if (fullSigned is { } signed)
            {
                await Journey(factory, db, state, crew.UserName!, pm.UserName!, supervisor.UserName!, signed, UploadVerified, scenario, workClock, locationRework);
                return;
            }
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt == 1 && recreateHost)
                {
                    await factory.DisposeAsync();
                    factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString,
                        allowExternalStorage: true, configureTestServices: minio.Configure);
                }
                using var scope = factory.Services.CreateScope();
                Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOfflineRepairCommandAdapter>());
                using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
                await H5OfflinePositiveHttpTests.LoginAsync(client, crew.UserName!);
                if (attempt == 0)
                {
                    using var taskResponse = await client.GetAsync($"/api/v1/projects/{source.Project}/field-inspection-tasks/{state.First.TaskId}");
                    Assert.Equal(HttpStatusCode.OK, taskResponse.StatusCode);
                    var task = await taskResponse.Content.ReadFromJsonAsync<JsonElement>();
                    var context = task.GetProperty("repairContext");
                    var taskVersion = task.GetProperty("version").GetString();
                    Assert.Equal("CONDITIONAL_FT", task.GetProperty("mode").GetString());
                    Assert.Equal("FAST_TRACK", context.GetProperty("mode").GetString());
                    Assert.Equal(state.Item, context.GetProperty("itemId").GetGuid());
                    Assert.Equal($"\"{taskVersion}\"", taskResponse.Headers.ETag!.Tag);
                    var itemVersion = await db.RepairItems.AsNoTracking().Where(row => row.Id == state.Item)
                        .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync();
                    Assert.Equal(Convert.ToBase64String(itemVersion), context.GetProperty("itemVersion").GetString());
                    Assert.Equal(JsonValueKind.Null, context.GetProperty("attempt").ValueKind);
                    output.WriteLine("FAST_TRACK API-080 response excerpt: " + JsonSerializer.Serialize(new
                    { mode = task.GetProperty("mode"), version = taskVersion, repairContext = context }));
                }
                using var response = await H5OfflinePositiveHttpTests.PostAsync(client, route, state.Batch);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var result = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0];
                Assert.True(result.GetProperty("durableAcknowledgment").GetBoolean(), result.GetRawText());
                Assert.Equal(state.Operation.EffectId, result.GetProperty("effectId").GetGuid());
                Assert.Equal("UNCERTAIN", result.GetProperty("timeProvenance").GetString());
                var claimRoute = $"/api/v1/projects/{source.Project}/repair-packages/{state.Package}/items/{state.Item}/tasks/{state.First.TaskId}/late-claims";
                using var claim = await H5OfflinePositiveHttpTests.PostAsync(client, claimRoute,
                    new RepairLateClaimCreateInput(state.Operation.OriginId, "Already committed"));
                Assert.Equal(HttpStatusCode.Conflict, claim.StatusCode);
                Assert.Equal("late_claim_binding_not_current", (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
                using var receiptResponse = await client.GetAsync($"/api/v1/projects/{source.Project}/offline/origins/{state.Operation.OriginId}");
                Assert.Equal(HttpStatusCode.OK, receiptResponse.StatusCode);
                var receipt = await receiptResponse.Content.ReadFromJsonAsync<JsonElement>();
                Assert.True(receipt.GetProperty("durableAcknowledgment").GetBoolean());
                Assert.Equal(state.Operation.EffectId, receipt.GetProperty("effectId").GetGuid());
            }
        }
        finally { await factory.DisposeAsync(); }
        Assert.Equal(1, await db.Set<RepairExecutionStart>().CountAsync(row => row.ItemId == state.Item));
        Assert.Equal(1, await db.Set<OfflineOperationResult>().CountAsync(row => row.ProjectId == source.Project && row.DurableAck));
        var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleAsync(row => row.Id == state.Authorization);
        Assert.Equal(state.First.Id, authorization.FirstStartOriginId); Assert.Equal(state.Expiry, authorization.ExpiresAt);
        Assert.Null((await db.Set<RepairExecutionStart>().AsNoTracking().SingleAsync(row => row.ItemId == state.Item)).VerifiedOriginalAt);

        async Task<StoredFile> UploadVerified(Guid project, Guid target, Guid actor, string purpose, string mime)
        {
            await H5OfflinePositiveHttpTests.LoginAsync(producer, actor == crew.Id ? crew.UserName! : supervisor.UserName!);
            // Explicit synthetic local content, never copied from or relabelled from TEST_ONLY sources.
            var bytes = mime == "application/pdf" ? System.Text.Encoding.ASCII.GetBytes(
                "%PDF-1.4\n% Synthetic isolated backend fixture; NOT a real road acceptance document.\n%%EOF")
                : Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////2wBDAf//////////////////////////////////////////////////////////////////////////////////////wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAX/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIQAxAAAAF//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABBQJ//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAwEBPwF//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAgEBPwF//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQAGPwJ//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPyF//9oADAMBAAIAAwAAABD/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAEDAQE/EB//xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAECAQE/EB//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/EB//2Q==");
            var checksum = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var created = await Wire(await H5OfflinePositiveHttpTests.PostAsync(producer, "/api/v1/uploads", new
            {
                purpose = purpose == "HANDOVER_DOCUMENT" ? "DOCUMENT" : purpose,
                projectId = project,
                targetId = target,
                fileName = mime == "application/pdf" ? "isolated-synthetic.pdf" : "isolated-before.jpg",
                mediaType = mime,
                sizeBytes = bytes.Length,
                checksumSha256 = checksum
            }), 201);
            var id = created.GetProperty("id").GetGuid(); var fileId = created.GetProperty("fileId").GetGuid();
            var path = $"/api/v1/uploads/{id}";
            var urls = await Wire(await H5OfflinePositiveHttpTests.PostAsync(producer, path + "/part-urls", new { partNumbers = new[] { 1 } }), 200);
            using var storage = new HttpClient(); using var body = new ByteArrayContent(bytes);
            using var put = await storage.PutAsync(urls.GetProperty("parts")[0].GetProperty("url").GetString(), body);
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            var session = await Wire(await producer.GetAsync(path), 200);
            await Wire(await H5OfflinePositiveHttpTests.PostAsync(producer, path + "/complete", new
            { parts = new[] { new { partNumber = 1, eTag = put.Headers.ETag!.Tag } }, checksumSha256 = checksum }, session.GetProperty("version").GetString()), 202);
            await using (var services = factory.Services.CreateAsyncScope())
                await services.ServiceProvider.GetRequiredService<IUploadService>().ProcessOneVerificationAsync();
            Assert.Equal("VERIFIED", (await Wire(await producer.GetAsync(path), 200)).GetProperty("status").GetString());
            // Clear EF's tracked upload facts before repository source resolution.
            db.ChangeTracker.Clear();
            return await db.Files.AsNoTracking().SingleAsync(row => row.Id == fileId);
        }

        async Task<RoadCoverageResult> ConfirmCoverage(RoadCoverageCommand command)
        {
            await H5OfflinePositiveHttpTests.LoginAsync(producer, supervisor.UserName!);
            var path = $"/api/v1/projects/{source.Project}/road-coverage";
            using var current = await producer.GetAsync(path); Assert.Equal(HttpStatusCode.OK, current.StatusCode);
            var read = await current.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(command.ExpectedVersion, read.GetProperty("version").GetString());
            var stale = await Wire(await H5OfflinePositiveHttpTests.PostAsync(producer, path,
                command.Input with { HandoverVersion = new string('0', 64) }, command.ExpectedVersion), 409);
            Assert.Equal("coverage_source_stale", stale.GetProperty("code").GetString());
            var confirmed = await Wire(await H5OfflinePositiveHttpTests.PostAsync(producer, path, command.Input, command.ExpectedVersion), 201);
            output.WriteLine("ISOLATED_COVERAGE_PRODUCER " + confirmed.GetRawText());
            return new(201);
        }

        static async Task<JsonElement> Wire(HttpResponseMessage response, int expected)
        {
            var raw = await response.Content.ReadAsStringAsync();
            Assert.True((int)response.StatusCode == expected, $"Expected {expected}, got {(int)response.StatusCode}: {raw}");
            return JsonDocument.Parse(raw).RootElement.Clone();
        }
    }

    private sealed class ExecutionTestClock : TimeProvider
    {
        internal DateTimeOffset? Current { get; set; }
        public override DateTimeOffset GetUtcNow() => Current ?? DateTimeOffset.UtcNow;
    }
}
