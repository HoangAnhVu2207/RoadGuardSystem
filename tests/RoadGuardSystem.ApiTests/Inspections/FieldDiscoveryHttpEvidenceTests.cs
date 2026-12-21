using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Files;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

[Collection(AuthenticationApiFixture.Name)]
public sealed class FieldDiscoveryHttpEvidenceTests(AuthenticationSqlServerFixture sql)
{
    private const string Password = "Current1!";
    private static readonly byte[] Photo = [255, 216, 255, 217];
    private static readonly string Checksum = Convert.ToHexString(SHA256.HashData(Photo)).ToLowerInvariant();

    [Theory]
    [InlineData("LINK_EXISTING")]
    [InlineData("KEEP_NEW")]
    [InlineData("REQUEST_SUPPLEMENT")]
    public async Task CrewPhotoIsPrivateUntilSubmittedAndPmDecisionPreservesParentTask(string review)
    {
        var pm = await sql.CreateUserAsync($"discovery-pm-{Guid.NewGuid():N}", Password, UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"discovery-crew-{Guid.NewGuid():N}", Password, UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"discovery-other-{Guid.NewGuid():N}", Password, UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"discovery-reporter-{Guid.NewGuid():N}", Password, UserRoleCode.Reporter);
        var outsidePm = await sql.CreateUserAsync($"discovery-outside-pm-{Guid.NewGuid():N}", Password, UserRoleCode.ProjectManager);
        var source = await H3FieldInspectionWorkflowHttpTests.Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services =>
            {
                services.RemoveAll<IUploadObjectStorage>();
                services.AddSingleton<IUploadObjectStorage>(new PhotoStorage());
            });
        using var manager = await WebCookieTestClient.Login(factory, pm.Email!);
        using var crewClient = await WebCookieTestClient.Login(factory, crew.Email!);
        using var otherClient = await WebCookieTestClient.Login(factory, other.Email!);
        using var outside = await WebCookieTestClient.Login(factory, outsidePm.Email!);
        var project = $"/api/v1/projects/{source.Project}";
        var tasks = project + "/field-inspection-tasks";
        using var taskCreated = await PostAsync(manager, tasks, new
        {
            defectId = source.Defect,
            defectVersion = source.Version,
            sourceKind = "REPORTER",
            routeVersionId = source.Route,
            segmentSetId = source.Set,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 4,
            measurementScope = "{}",
            assignedToUserId = crew.Id,
            dueAt = DateTimeOffset.UtcNow.AddDays(1)
        });
        var taskBody = await ReadAsync(taskCreated, HttpStatusCode.Created);
        var task = tasks + "/" + taskBody.GetProperty("id").GetGuid();
        using var accepted = await PostAsync(crewClient, task + "/accept", new { reason = "Accept" }, taskCreated.Headers.ETag?.Tag);
        await ReadAsync(accepted, HttpStatusCode.Created);
        using var afterAccept = await crewClient.GetAsync(task);
        await ReadAsync(afterAccept, HttpStatusCode.OK);
        using var started = await PostAsync(crewClient, task + "/start",
            new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, afterAccept.Headers.ETag?.Tag);
        await ReadAsync(started, HttpStatusCode.Created);

        using var draft = await PostAsync(crewClient, task + "/observations", new { clientObservationId = Guid.NewGuid() });
        var draftBody = await ReadAsync(draft, HttpStatusCode.Created);
        var observationId = draftBody.GetProperty("id").GetGuid();
        var observation = project + "/field-observations/" + observationId;
        Assert.Equal("DRAFT", draftBody.GetProperty("state").GetString());
        Assert.EndsWith(observation, draft.Headers.Location?.OriginalString);
        using var managerDraft = await manager.GetAsync(observation);
        Assert.Equal(HttpStatusCode.NotFound, managerDraft.StatusCode);

        var uploadRequest = new
        {
            purpose = FieldDiscovery.PhotoPurpose,
            projectId = source.Project,
            targetId = observationId,
            fileName = "before.jpg",
            mediaType = "image/jpeg",
            sizeBytes = Photo.Length,
            checksumSha256 = Checksum
        };
        using var otherUpload = await PostAsync(otherClient, "/api/v1/uploads", uploadRequest);
        Assert.Equal(HttpStatusCode.Forbidden, otherUpload.StatusCode);
        using var upload = await PostAsync(crewClient, "/api/v1/uploads", uploadRequest);
        var uploadBody = await ReadAsync(upload, HttpStatusCode.Created);
        var file = "/api/v1/files/" + uploadBody.GetProperty("fileId").GetGuid();
        var session = "/api/v1/uploads/" + uploadBody.GetProperty("id").GetGuid();
        using var parts = await PostAsync(crewClient, session + "/part-urls", new { partNumbers = new[] { 1 } });
        await ReadAsync(parts, HttpStatusCode.OK);
        using var status = await crewClient.GetAsync(session);
        await ReadAsync(status, HttpStatusCode.OK);
        using var complete = await PostAsync(crewClient, session + "/complete",
            new { parts = new[] { new { partNumber = 1, eTag = "photo-etag" } }, checksumSha256 = Checksum },
            status.Headers.ETag?.Tag);
        await ReadAsync(complete, HttpStatusCode.Accepted);
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IUploadService>().ProcessOneVerificationAsync();

        using var metadata = await crewClient.GetAsync(file);
        Assert.Equal("VERIFIED", (await ReadAsync(metadata, HttpStatusCode.OK)).GetProperty("status").GetString());
        using var beforeReport = await manager.GetAsync(file + "/content");
        Assert.Equal(HttpStatusCode.Forbidden, beforeReport.StatusCode);

        await using var db = sql.CreateDbContext();
        var defectType = await db.Defects.AsNoTracking().Where(row => row.Id == source.Defect)
            .Select(row => row.DefectTypeCode).SingleAsync();
        var submission = new
        {
            originId = Guid.NewGuid(),
            description = "Road edge damage",
            defectTypeCode = defectType,
            severity = DefectSeverity.Low,
            observedAt = DateTimeOffset.UtcNow,
            evidence = new[] { new { fileId = uploadBody.GetProperty("fileId").GetGuid(), checksumSha256 = Checksum } }
        };
        using var differentDraft = await PostAsync(crewClient, task + "/observations", new { clientObservationId = Guid.NewGuid() });
        var wrongObservation = project + "/field-observations/" + (await ReadAsync(differentDraft, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var wrongPhoto = await PostAsync(crewClient, wrongObservation + "/submissions", submission, differentDraft.Headers.ETag?.Tag);
        Assert.Equal("evidence_scope_mismatch", (await ReadAsync(wrongPhoto, HttpStatusCode.Conflict)).GetProperty("code").GetString());

        var withoutPhoto = new
        {
            originId = Guid.NewGuid(),
            submission.description,
            submission.defectTypeCode,
            submission.severity,
            submission.observedAt
        };
        using var withoutPhotoSubmission = await PostAsync(crewClient, wrongObservation + "/submissions",
            withoutPhoto, differentDraft.Headers.ETag?.Tag);
        Assert.Equal("PENDING_PM", (await ReadAsync(withoutPhotoSubmission, HttpStatusCode.Created)).GetProperty("state").GetString());
        var keepNew = new { originId = Guid.NewGuid(), decision = "KEEP_NEW", reason = "New road edge damage" };
        using var rejected = await PostAsync(manager, wrongObservation + "/decisions", keepNew, withoutPhotoSubmission.Headers.ETag?.Tag);
        Assert.Equal("field_observation_before_photo_required", (await ReadAsync(rejected, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        using var untouched = await manager.GetAsync(wrongObservation);
        var untouchedBody = await ReadAsync(untouched, HttpStatusCode.OK);
        Assert.Equal("PENDING_PM", untouchedBody.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, untouchedBody.GetProperty("defectId").ValueKind);
        Assert.Single(untouchedBody.GetProperty("history").EnumerateArray());

        using var submitted = await PostAsync(crewClient, observation + "/submissions", submission, draft.Headers.ETag?.Tag);
        var pending = await ReadAsync(submitted, HttpStatusCode.Created);
        Assert.Equal("PENDING_PM", pending.GetProperty("state").GetString());
        var reasons = pending.GetProperty("reasonCodes").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("FIELD_GRANT_REQUIRED", reasons);
        Assert.Contains("FIELD_LOCATION_UNVERIFIED", reasons);
        Assert.DoesNotContain("FIELD_BEFORE_EVIDENCE_REQUIRED", reasons);
        using var replay = await PostAsync(crewClient, observation + "/submissions", submission, draft.Headers.ETag?.Tag);
        Assert.Equal(pending.GetRawText(), (await ReadAsync(replay, HttpStatusCode.Created)).GetRawText());
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));

        using var managerView = await manager.GetAsync(observation);
        Assert.Equal("PENDING_PM", (await ReadAsync(managerView, HttpStatusCode.OK)).GetProperty("state").GetString());
        using var download = await manager.GetAsync(file + "/content");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("image/jpeg", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Photo, await download.Content.ReadAsByteArrayAsync());
        foreach (var outsider in new[] { outside, otherClient })
        {
            using var denied = await outsider.GetAsync(file + "/content");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        using var decided = await PostAsync(manager, observation + "/decisions",
            new
            {
                originId = Guid.NewGuid(),
                decision = review,
                reason = "Reviewed damage",
                defectId = review == "LINK_EXISTING" ? (Guid?)source.Defect : null
            },
            managerView.Headers.ETag?.Tag);
        var decision = await ReadAsync(decided, HttpStatusCode.Created);
        if (review == "REQUEST_SUPPLEMENT")
        {
            Assert.Equal("SUPPLEMENT_REQUIRED", decision.GetProperty("state").GetString());
            using var resubmitted = await PostAsync(crewClient, observation + "/submissions",
                withoutPhoto with { originId = Guid.NewGuid() }, decided.Headers.ETag?.Tag);
            Assert.Equal("PENDING_PM", (await ReadAsync(resubmitted, HttpStatusCode.Created)).GetProperty("state").GetString());
            using var previousPhoto = await PostAsync(manager, observation + "/decisions", keepNew with { originId = Guid.NewGuid() },
                resubmitted.Headers.ETag?.Tag);
            Assert.Equal("field_observation_before_photo_required",
                (await ReadAsync(previousPhoto, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        }
        else
        {
            Assert.Equal(review, decision.GetProperty("state").GetString());
            var defect = decision.GetProperty("defectId").GetGuid();
            if (review == "LINK_EXISTING") Assert.Equal(source.Defect, defect);
            else Assert.NotEqual(source.Defect, defect);
        }
        Assert.Equal(2, decision.GetProperty("history").GetArrayLength());
        using var parent = await manager.GetAsync(task);
        Assert.Equal("InProgress", (await ReadAsync(parent, HttpStatusCode.OK)).GetProperty("status").GetString());
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object payload, string? tag = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        if (tag is not null) request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(tag));
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var json = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"Expected {status}, got {response.StatusCode} from {response.RequestMessage?.RequestUri}: {json}");
        return JsonSerializer.Deserialize<JsonElement>(json);
    }

    private sealed class PhotoStorage : IUploadObjectStorage
    {
        public Task<string> InitiateAsync(string key, string mediaType, CancellationToken token = default)
            => Task.FromResult($"photo-{key}");

        public Task<IReadOnlyList<PresignedUploadPart>> PresignPartsAsync(string key, string uploadId,
            IReadOnlyList<int> partNumbers, DateTimeOffset expiresAt, CancellationToken token = default)
            => Task.FromResult<IReadOnlyList<PresignedUploadPart>>(
                partNumbers.Select(number => new PresignedUploadPart(number, $"https://storage.invalid/{uploadId}/{number}", expiresAt)).ToArray());

        public Task<UploadObjectVerification> CompleteAndVerifyAsync(string key, string uploadId,
            IReadOnlyList<CompletedStoragePart> parts, CancellationToken token = default)
            => Task.FromResult(new UploadObjectVerification(Photo.Length, Checksum, "image/jpeg"));

        public Task<Stream> OpenReadAsync(string key, CancellationToken token = default)
            => Task.FromResult<Stream>(new MemoryStream(Photo, writable: false));
    }
}
