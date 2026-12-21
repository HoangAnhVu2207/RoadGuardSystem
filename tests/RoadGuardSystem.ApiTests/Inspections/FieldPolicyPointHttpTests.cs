using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Services.Messaging;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

[CollectionDefinition(Name)]
public sealed class FieldPolicyPointApiFixture : ICollectionFixture<AuthenticationSqlServerFixture>
{
    public const string Name = "field-policy-point-isolated-sql";
}
[Collection(FieldPolicyPointApiFixture.Name)]
public sealed partial class FieldPolicyPointHttpTests(AuthenticationSqlServerFixture sql)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed class PointClock : TimeProvider
    {
        public DateTimeOffset? Advanced { get; set; }
        public override DateTimeOffset GetUtcNow() => Advanced ?? DateTimeOffset.UtcNow;
    }

    private sealed class PointErrorLog : Microsoft.Extensions.Logging.ILoggerProvider, Microsoft.Extensions.Logging.ILogger
    {
        public string Failure { get; private set; } = "Unhandled point sync failure";
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => level >= Microsoft.Extensions.Logging.LogLevel.Error;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null) Failure = exception.GetBaseException().Message + "\n" + exception.GetBaseException().StackTrace;
        }
    }

    private async Task<HttpClient> Login(AuthenticationWebApplicationFactory factory, Guid id)
    {
        await using var db = sql.CreateDbContext();
        var email = await db.Users.Where(x => x.Id == id).Select(x => x.Email).SingleAsync();
        return await WebCookieTestClient.Login(factory, email!);
    }
    private static string Quote(string version) => "\"" + version + "\"";
    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, object input, string? etag = null, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        if (etag is not null) request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(etag));
        return await client.SendAsync(request);
    }
    private static async Task<JsonElement> Body(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != expected)
        {
            using var error = JsonDocument.Parse(body);
            var root = error.RootElement;
            var code = root.TryGetProperty("code", out var c) ? c.GetString() : "unavailable";
            var reasons = root.TryGetProperty("reasonCodes", out var r) ? r.ToString() : "";
            Assert.Fail($"Expected {expected}, got {response.StatusCode}; code={code}; reasons={reasons}");
        }
        return JsonSerializer.Deserialize<JsonElement>(body);
    }
    private static object UploadBody(Guid project, Guid point, string purpose, byte[] bytes) => new
    {
        projectId = project,
        targetId = point,
        purpose,
        fileName = "point.jpg",
        mediaType = "image/jpeg",
        sizeBytes = bytes.Length,
        checksumSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
    };
    private static async Task<FieldPointPhotoInput> Upload(AuthenticationWebApplicationFactory factory, HttpClient crew,
        Guid project, Guid point, string purpose, byte marker)
    {
        byte[] bytes = [255, 216, 255, marker, 255, 217];
        var storagePurpose = purpose switch { "BEFORE" => FieldDiscovery.PhotoPurpose, "MEASUREMENT" => FieldDiscovery.MeasurementPhotoPurpose, _ => FieldDiscovery.AfterPhotoPurpose };
        using var created = await Post(crew, "/api/v1/uploads", UploadBody(project, point, storagePurpose, bytes));
        var upload = await Body(created, HttpStatusCode.Created); var uploadId = upload.GetProperty("id").GetGuid();
        using var urls = await Post(crew, $"/api/v1/uploads/{uploadId}/part-urls", new { partNumbers = new[] { 1 } });
        var part = (await Body(urls, HttpStatusCode.OK)).GetProperty("parts")[0].GetProperty("url").GetString();
        using var storageClient = new HttpClient(); using var payload = new ByteArrayContent(bytes);
        payload.Headers.ContentType = new("image/jpeg");
        using var sent = await storageClient.PutAsync(part, payload);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode); Assert.NotNull(sent.Headers.ETag);
        using var session = await crew.GetAsync($"/api/v1/uploads/{uploadId}");
        using var completed = await Post(crew, $"/api/v1/uploads/{uploadId}/complete", new
        {
            checksumSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            parts = new[] { new { partNumber = 1, eTag = sent.Headers.ETag!.Tag } }
        }, session.Headers.ETag!.Tag);
        await Body(completed, HttpStatusCode.Accepted);
        await using (var service = factory.Services.CreateAsyncScope())
            await service.ServiceProvider.GetRequiredService<IUploadService>().ProcessOneVerificationAsync();
        using var verified = await crew.GetAsync($"/api/v1/uploads/{uploadId}");
        var result = await Body(verified, HttpStatusCode.OK);
        Assert.Equal("VERIFIED", result.GetProperty("status").GetString());
        return new(upload.GetProperty("fileId").GetGuid(), Guid.NewGuid(), purpose,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), result.GetProperty("version").GetString()!, DateTimeOffset.UtcNow);
    }

    private static async Task FinishPreviousRepair(RoadGuardDbContext db, GenuineProtectedSource.Source source, ND01OriginalWindowFixture.State old)
    {
        var receipts = new IdempotencyOperationService(db); var repairs = new RepairWorkflowRepository(db, receipts, TimeProvider.System);
        var field = new FieldInspectionWorkflowRepository(db, receipts, TimeProvider.System);
        async Task<string> ItemVersion() => Convert.ToBase64String(await db.RepairItems.Where(x => x.Id == old.Item).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        async Task<bool> Guard(CancellationToken token) => await new ProjectScopeGuard(new ProjectMembershipReadModel(db), TimeProvider.System).AuthorizeAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, token) is not null;
        var start = await repairs.StartExecutionAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, old.Package, old.Item, old.First.TaskId,
            new(Guid.NewGuid(), old.First.Id, DateTimeOffset.UtcNow, old.Operation.Repair!.Start!.AssessmentId), Guid.NewGuid().ToString(), await ItemVersion()), default);
        Assert.Equal(201, start.Status);
        var startId = await db.Set<RepairExecutionStart>().Where(x => x.ItemId == old.Item).Select(x => x.Id).SingleAsync();
        var finish = await repairs.FinishExecutionAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, old.Package, old.Item, old.First.TaskId,
            new(Guid.NewGuid(), startId, DateTimeOffset.UtcNow), Guid.NewGuid().ToString(), start.Version!), default);
        Assert.Equal(201, finish.Status);
        var now = DateTimeOffset.UtcNow; var file = StoredFile.Create(Guid.NewGuid(), "owned/legacy/" + Guid.NewGuid(), "legacy.jpg", "image/jpeg", 4, new string('e', 64), source.Crew, now, null);
        var upload = UploadSession.Create(Guid.NewGuid(), file.Id, source.Crew, file.StorageUri, "AFTER", "image/jpeg", 4, file.Checksum, 8388608, now.AddHours(1));
        upload.StartUploading("fixture", now); db.AddRange(file, upload, FileScope.Create(Guid.NewGuid(), file.Id, source.Project, old.First.TaskId, source.Crew, "AFTER", now)); await db.SaveChangesAsync();
        upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now); await db.SaveChangesAsync(); upload.MarkVerified(); await db.SaveChangesAsync();
        var taskVersion = Convert.ToBase64String(await db.FieldInspectionTasks.Where(x => x.Id == old.First.TaskId).Select(x => x.RowVersion).SingleAsync());
        var submitted = await field.ExecuteAsync(new(source.Project, old.First.TaskId, "submit", new FieldSubmissionInputFact(Guid.NewGuid(), old.First.Id, null,
            [new("depth", "DepressionDepth", 0, "KNOWN", null, "LENGTH", "mm", null, null, "road", "gauge", "depth")],
            [new(Guid.NewGuid(), file.Id, "AFTER", file.Checksum, file.MimeType, now, "POST_REPAIR_CAPTURE")],
            new("POSITION_CHECKLIST", "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", null, null, ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1), "REPAIR_CLAIM", true, null),
            Guid.NewGuid().ToString(), taskVersion, new(source.Crew, UserRoleCode.RepairCrew, source.Crew, "DIRECT", true)), Guard, default);
        Assert.Equal(201, submitted.Status);
        var intake = await db.Set<FieldInspectionSubmission>().AsNoTracking().SingleAsync(x => x.TaskId == old.First.TaskId);
        var finishId = await db.Set<RepairExecutionFinish>().Where(x => x.ItemId == old.Item).Select(x => x.Id).SingleAsync();
        var attempt = await repairs.SubmitAttemptAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, old.Package, old.Item, old.First.TaskId,
            new(intake.Id, intake.ContentHash, finishId), Guid.NewGuid().ToString(), await ItemVersion()), default); Assert.Equal(201, attempt.Status);
        var review = await repairs.ReviewAttemptAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, old.Package, old.Item, old.First.TaskId,
            new(intake.Id, "ACCEPT", "Legacy verified history"), Guid.NewGuid().ToString(), attempt.Version!), default); Assert.Equal(201, review.Status);
        var final = await repairs.ConfirmFinalAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, old.Package, old.Item,
            new("Legacy final, not a point bypass"), Guid.NewGuid().ToString(), review.Version!), default); Assert.Equal(201, final.Status);
    }
}
