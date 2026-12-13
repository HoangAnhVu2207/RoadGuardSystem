using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

[Collection(AuthenticationApiFixture.Name)]
public sealed class FieldDiscoveryValidationHttpTests(AuthenticationSqlServerFixture sql)
{
    private const string Password = "Current1!";
    private static readonly string Checksum = new('d', 64);

    public static TheoryData<string, string, string, decimal?, string?> InvalidMeasurements => new()
    {
        { "bogus", "LENGTH", "mm", 1m, null },
        { "Unknown", "LENGTH", "mm", 1m, null },
        { "0", "LENGTH", "mm", 1m, null },
        { "255", "LENGTH", "mm", 1m, null },
        { "256", "LENGTH", "mm", 1m, null },
        { "Area", "LENGTH", "mm", 1m, null },
        { "Area", "AREA", "m2", 1m, null },
        { "DepressionDepth", "AREA", "m²", 1m, null },
        { "DepressionDepth", "LENGTH", "m²", 1m, null },
        { "DepressionDepth", "LENGTH", "mm", -0.000001m, null },
        { "DepressionDepth", "LENGTH", "mm", 10000000000000m, null },
        { "DepressionDepth", "LENGTH", "mm", 1.0000001m, null },
        { "Area", "AREA", "mm", null, "Instrument unavailable" }
    };

    [Theory]
    [MemberData(nameof(InvalidMeasurements))]
    public async Task InvalidMeasurementLeavesDraftAndRelatedRowsIntact(string type, string dimension, string unit,
        decimal? value, string? unknownReason)
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var (draft, crew, otherEmail) = await CreateDraftAsync(factory);
        using (crew)
        {
            var input = Submission(draft) with
            {
                Measurements = [Measurement("measurement", type, dimension, unit, value, unknownReason)]
            };
            await AssertRejectedWithoutWritesAsync(crew, draft, input);
        }
    }

    [Fact]
    public async Task FuturePhotoCaptureTimeIsRejectedBeforeEvidenceScopeLookup()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var (draft, crew, _) = await CreateDraftAsync(factory);
        using (crew)
        {
            var input = Submission(draft) with
            {
                Evidence = [new(Guid.NewGuid(), Checksum, null, null, DateTimeOffset.UtcNow.AddDays(1))]
            };
            await AssertRejectedWithoutWritesAsync(crew, draft, input);
        }
    }

    [Fact]
    public async Task ValidBoundariesAndOptionalMetadataReachPendingReviewAndReplayWithinScope()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var (draft, crew, otherEmail) = await CreateDraftAsync(factory);
        using (crew)
        using (var other = await WebCookieTestClient.Login(factory, otherEmail))
        {
            var dated = await SeedVerifiedPhotoAsync(draft);
            var undated = await SeedVerifiedPhotoAsync(draft);
            var captureTime = DateTimeOffset.UtcNow;
            var input = Submission(draft) with
            {
                Evidence = [new(dated, Checksum, null, null, captureTime), new(undated, Checksum, null, null, null)],
                Measurements =
                [
                    Measurement("area", "aReA", "AREA", " M² ", 9999999999999.999999m),
                    Measurement("depth", "DepressionDepth", "LENGTH", " MM ", 0m),
                    Measurement("length", "5", "LENGTH", "cm", 1.0000010m),
                    Measurement("width", "DepressionWidth", "LENGTH", "m", null, "Instrument unavailable")
                ]
            };
            var key = Guid.NewGuid().ToString("N");
            using var submitted = await PostAsync(crew, draft.Path + "/submissions", input, draft.Tag, key);
            var pending = await ReadAsync(submitted, HttpStatusCode.Created);
            Assert.Equal("PENDING_PM", pending.GetProperty("state").GetString());
            var entry = Assert.Single(pending.GetProperty("history").EnumerateArray());
            var payload = entry.GetProperty("payload");
            var measurements = payload.GetProperty("measurements");
            Assert.Equal(9999999999999.999999m, measurements[0].GetProperty("value").GetDecimal());
            Assert.Equal("aReA", measurements[0].GetProperty("type").GetString());
            Assert.Equal(" M² ", measurements[0].GetProperty("unit").GetString());
            Assert.Equal(0m, measurements[1].GetProperty("value").GetDecimal());
            Assert.Equal(1.000001m, measurements[2].GetProperty("value").GetDecimal());
            Assert.Equal("UNKNOWN", measurements[3].GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, measurements[3].GetProperty("value").ValueKind);
            Assert.Equal(captureTime, payload.GetProperty("evidence")[0].GetProperty("capturedAt").GetDateTimeOffset());

            foreach (var replayKey in new[] { key, Guid.NewGuid().ToString("N") })
            {
                using var replay = await PostAsync(crew, draft.Path + "/submissions", input, draft.Tag, replayKey);
                Assert.Equal(pending.GetRawText(), (await ReadAsync(replay, HttpStatusCode.Created)).GetRawText());
                Assert.Equal(submitted.Headers.ETag?.Tag, replay.Headers.ETag?.Tag);
                Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
            }

            using var wrongActor = await PostAsync(other, draft.Path + "/submissions", input, draft.Tag, key);
            Assert.Equal("not_found", (await ReadAsync(wrongActor, HttpStatusCode.NotFound)).GetProperty("code").GetString());
            using var wrongProject = await PostAsync(crew,
                $"/api/v1/projects/{Guid.NewGuid()}/field-observations/{draft.Id}/submissions", input, draft.Tag, key);
            Assert.Equal("access_forbidden",
                (await ReadAsync(wrongProject, HttpStatusCode.Forbidden)).GetProperty("code").GetString());

            await using var db = sql.CreateDbContext();
            var stored = await db.Set<FieldDiscoveryEntry>().SingleAsync(row => row.ObservationId == draft.Id);
            Assert.Equal(2, await db.Set<FieldDiscoveryEvidence>().CountAsync(row => row.EntryId == stored.Id));
        }
    }

    private async Task AssertRejectedWithoutWritesAsync(HttpClient crew, Draft draft, FieldDiscoverySubmitInput input)
    {
        var before = await DurableCountsAsync(draft);
        using var response = await PostAsync(crew, draft.Path + "/submissions", input, draft.Tag);
        using var current = await crew.GetAsync(draft.Path);
        var body = await ReadAsync(current, HttpStatusCode.OK);
        Assert.Equal("validation_error", (await ReadAsync(response, HttpStatusCode.BadRequest)).GetProperty("code").GetString());
        Assert.Equal("DRAFT", body.GetProperty("state").GetString());
        Assert.Equal(draft.Tag, current.Headers.ETag?.Tag);
        Assert.Empty(body.GetProperty("history").EnumerateArray());
        Assert.Equal(before, await DurableCountsAsync(draft));

        await using var db = sql.CreateDbContext();
        var row = await db.Set<FieldDiscovery>().SingleAsync(row => row.Id == draft.Id);
        Assert.Null(row.LatestSubmissionId);
        Assert.Null(row.DefectId);
        Assert.Null(row.RepairItemId);
    }

    private async Task<(int Entries, int Evidence, int Defects, int Tasks, int Repairs, int Outbox, int Receipts)> DurableCountsAsync(Draft draft)
    {
        await using var db = sql.CreateDbContext();
        return (await db.Set<FieldDiscoveryEntry>().CountAsync(row => row.ObservationId == draft.Id),
            await db.Set<FieldDiscoveryEvidence>().CountAsync(),
            await db.Defects.CountAsync(row => row.ProjectId == draft.Project),
            await db.FieldInspectionTasks.CountAsync(row => row.ProjectId == draft.Project),
            await db.Set<RepairItem>().CountAsync(row => row.ProjectId == draft.Project),
            await db.Set<OutboxMessage>().CountAsync(),
            await db.IdempotencyRecords.CountAsync(row => row.ProjectId == draft.Project));
    }

    private async Task<Guid> SeedVerifiedPhotoAsync(Draft draft)
    {
        await using var db = sql.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var photo = StoredFile.Create(Guid.NewGuid(), "private/observation/" + Guid.NewGuid(), "evidence.jpg",
            "image/jpeg", 4, Checksum, draft.Crew, now, null);
        var session = UploadSession.Create(Guid.NewGuid(), photo.Id, draft.Crew, photo.StorageUri, FieldDiscovery.PhotoPurpose,
            photo.MimeType, photo.SizeBytes, photo.Checksum, 8388608, now.AddDays(1));
        session.StartUploading("fixture", now);
        db.AddRange(photo, session,
            FileScope.Create(Guid.NewGuid(), photo.Id, draft.Project, draft.Id, draft.Crew, FieldDiscovery.PhotoPurpose, now));
        await db.SaveChangesAsync();
        session.StartVerification(Convert.ToBase64String(session.RowVersion), now);
        await db.SaveChangesAsync();
        session.MarkVerified();
        await db.SaveChangesAsync();
        return photo.Id;
    }

    private async Task<(Draft Draft, HttpClient Crew, string OtherEmail)> CreateDraftAsync(AuthenticationWebApplicationFactory factory)
    {
        var pm = await sql.CreateUserAsync($"discovery-pm-{Guid.NewGuid():N}", Password, UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"discovery-crew-{Guid.NewGuid():N}", Password, UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"discovery-other-{Guid.NewGuid():N}", Password, UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"discovery-reporter-{Guid.NewGuid():N}", Password, UserRoleCode.Reporter);
        var source = await H3FieldInspectionWorkflowHttpTests.Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id);
        using var manager = await WebCookieTestClient.Login(factory, pm.Email!);
        var client = await WebCookieTestClient.Login(factory, crew.Email!);
        try
        {
            var project = $"/api/v1/projects/{source.Project}";
            var tasks = project + "/field-inspection-tasks";
            using var created = await PostAsync(manager, tasks, new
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
            var task = tasks + "/" + (await ReadAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
            using var accepted = await PostAsync(client, task + "/accept", new { reason = "Accept" }, created.Headers.ETag?.Tag);
            await ReadAsync(accepted, HttpStatusCode.Created);
            using var afterAccept = await client.GetAsync(task);
            await ReadAsync(afterAccept, HttpStatusCode.OK);
            using var started = await PostAsync(client, task + "/start",
                new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, afterAccept.Headers.ETag?.Tag);
            await ReadAsync(started, HttpStatusCode.Created);
            using var draft = await PostAsync(client, task + "/observations", new { clientObservationId = Guid.NewGuid() });
            var draftBody = await ReadAsync(draft, HttpStatusCode.Created);
            var id = draftBody.GetProperty("id").GetGuid();
            await using var db = sql.CreateDbContext();
            var defectType = await db.Defects.Where(row => row.Id == source.Defect)
                .Select(row => row.DefectTypeCode).SingleAsync();
            return (new(id, source.Project, crew.Id, project + "/field-observations/" + id,
                Assert.IsType<EntityTagHeaderValue>(draft.Headers.ETag).Tag, defectType), client, other.Email!);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static FieldDiscoverySubmitInput Submission(Draft draft)
        => new(Guid.NewGuid(), null, "Road edge damage", draft.DefectType, DefectSeverity.Low, DateTimeOffset.UtcNow,
            null, null, null, null, null);

    private static RepairFieldMeasurementData Measurement(string sample, string type, string dimension, string unit,
        decimal? value, string? unknownReason = null)
        => new(sample, type, value, value is null ? "UNKNOWN" : "KNOWN", unknownReason, dimension, unit,
            null, null, null, "Ruler", "Manual");

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object payload,
        string? tag = null, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString("N"));
        if (tag is not null) request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(tag));
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var json = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"Expected {status}, got {response.StatusCode} from {response.RequestMessage?.RequestUri}: {json}");
        return JsonSerializer.Deserialize<JsonElement>(json);
    }

    private sealed record Draft(Guid Id, Guid Project, Guid Crew, string Path, string Tag, string DefectType);
}
