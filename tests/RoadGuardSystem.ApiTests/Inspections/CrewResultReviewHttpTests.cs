using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class CrewResultReviewHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task OnlyPmCanReviewOneVersionAndTheOriginalEvidenceStaysImmutable()
    {
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        await ApplyProposalAsync(db);
        var seed = await SeedResultsAsync(db, source);
        var secondManager = await sql.CreateUserAsync($"result-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        db.Add(new ProjectMember
        {
            Id = Guid.NewGuid(),
            ProjectId = source.Project,
            UserId = secondManager.Id,
            RoleCode = UserRoleCode.ProjectManager,
            Status = ProjectMemberStatus.Active,
            ValidFrom = new(2000, 1, 1)
        });
        await db.SaveChangesAsync();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, await Email(source.Pm));
        using var otherPm = await WebCookieTestClient.Login(factory, secondManager.Email!);
        using var supervisor = await WebCookieTestClient.Login(factory, await Email(source.Supervisor));
        using var crew = await WebCookieTestClient.Login(factory, await Email(source.Crew));
        var root = $"/api/v1/projects/{source.Project:D}/results";
        var path = $"{root}?taskId={seed.Task:D}";
        Task<string> Email(Guid actor) => db.Users.Where(user => user.Id == actor).Select(user => user.Email!).SingleAsync();

        using var crewRead = await crew.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, crewRead.StatusCode);
        using var noMembership = await pm.GetAsync($"/api/v1/projects/{Guid.NewGuid():D}/results?taskId={seed.Task:D}");
        Assert.Equal(HttpStatusCode.Forbidden, noMembership.StatusCode);
        using var unknownTask = await pm.GetAsync($"{root}?taskId={Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.NotFound, unknownTask.StatusCode);

        var all = (await BodyAsync(await pm.GetAsync(path))).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(5, all.Length);
        var pmPending = Assert.Single(all, item => item.GetProperty("resultId").GetGuid() == seed.Recheck);
        Assert.Equal("PENDING_PM", pmPending.GetProperty("state").GetString());
        Assert.True(pmPending.GetProperty("canReview").GetBoolean());
        Assert.Equal("MEDIUM", pmPending.GetProperty("severity").GetString());
        Assert.Equal(seed.Revision, pmPending.GetProperty("revisionId").GetGuid());
        Assert.Equal(3, pmPending.GetProperty("before").GetArrayLength());
        Assert.Equal(3, pmPending.GetProperty("after").GetArrayLength());

        var queue = $"/api/v1/projects/{source.Project:D}/operations/results";
        var cards = (await BodyAsync(await pm.GetAsync(queue))).GetProperty("items").EnumerateArray();
        var card = Assert.Single(cards, item => item.GetProperty("resultId").GetGuid() == seed.Recheck);
        Assert.Equal(seed.Revision, card.GetProperty("revisionId").GetGuid());
        Assert.Equal(20, card.GetProperty("measurements").GetProperty("lengthMm").GetInt32());
        foreach (var side in new[] { "before", "after" })
        {
            var photo = card.GetProperty(side)[0];
            Assert.Equal(pmPending.GetProperty(side)[0].GetProperty("fileId").GetGuid(), photo.GetProperty("fileId").GetGuid());
            var proof = Assert.Single(pmPending.GetProperty("evidenceRefs").EnumerateArray(),
                item => item.GetProperty("fileId").GetGuid() == photo.GetProperty("fileId").GetGuid());
            Assert.Equal(proof.GetProperty("sourceId").GetGuid(), photo.GetProperty("sourceId").GetGuid());
        }
        var supCard = Assert.Single((await BodyAsync(await supervisor.GetAsync(queue))).GetProperty("items").EnumerateArray());
        Assert.Equal(seed.Accepted, supCard.GetProperty("resultId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await crew.GetAsync(queue)).StatusCode);

        var firstPage = await BodyAsync(await pm.GetAsync(path + "&limit=3"));
        var cursor = firstPage.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var remainder = await BodyAsync(await pm.GetAsync(path + "&limit=3&cursor=" + Uri.EscapeDataString(cursor)));
        Assert.Equal(JsonValueKind.Null, remainder.GetProperty("nextCursor").ValueKind);
        var paged = firstPage.GetProperty("items").EnumerateArray().Concat(remainder.GetProperty("items").EnumerateArray())
            .Select(item => item.GetProperty("resultId").GetGuid()).ToArray();
        Assert.Equal(all.Select(item => item.GetProperty("resultId").GetGuid()), paged);

        var supView = Assert.Single((await BodyAsync(await supervisor.GetAsync(path))).GetProperty("items").EnumerateArray());
        Assert.Equal(seed.Accepted, supView.GetProperty("resultId").GetGuid());
        Assert.False(supView.GetProperty("canReview").GetBoolean());

        var recheckUrl = $"{root}/{seed.Recheck:D}/review";
        var etag = Tag(pmPending);
        var key = Guid.NewGuid();
        var command = new { decision = "VERIFY_AGAIN", reason = "Images need verification" };
        using var unreviewed = await DraftRecheckAsync(pm, source.Project, seed.Route, seed.Recheck, seed.Point);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unreviewed.StatusCode);
        using var forbidden = await ReviewAsync(supervisor, recheckUrl, command, key, etag);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var review = await ReviewAsync(pm, recheckUrl, command, key, etag);
        Assert.Equal("\"AAAAAAAAAAI=\"", review.Headers.ETag?.Tag);
        var reviewed = await BodyAsync(review);
        Assert.Equal("VERIFICATION_REQUIRED", reviewed.GetProperty("state").GetString());
        Assert.Equal(seed.Recheck, reviewed.GetProperty("sourceResultId").GetGuid());
        Assert.Equal(seed.Point, reviewed.GetProperty("pointId").GetGuid());
        Assert.Equal(source.Defect, reviewed.GetProperty("defectId").GetGuid());
        Assert.Equal("MEDIUM", reviewed.GetProperty("severity").GetString());

        using var replay = await ReviewAsync(pm, recheckUrl, command, key, etag);
        Assert.Equal(reviewed.GetRawText(), (await BodyAsync(replay)).GetRawText());
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        using var stale = await ReviewAsync(pm, recheckUrl, command, Guid.NewGuid(), etag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var conflict = await ReviewAsync(pm, recheckUrl, new { decision = "ACCEPT", reason = "Changed" }, key, etag);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var evidence = await db.Database.SqlQuery<string>($"SELECT ResultJson AS [Value] FROM dbo.CrewTaskResults WHERE Id={seed.Recheck}")
            .SingleAsync();
        Assert.Equal(seed.Payload, evidence);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskResultReviews WHERE ResultId={seed.Recheck}
            """).SingleAsync());

        using var wrongPoint = await DraftRecheckAsync(pm, source.Project, seed.Route, seed.Recheck, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongPoint.StatusCode);
        using var wrongRoute = await DraftRecheckAsync(pm, source.Project, seed.OtherRoute, seed.Recheck, seed.Point);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongRoute.StatusCode);
        using var draft = await DraftRecheckAsync(pm, source.Project, seed.Route, seed.Recheck, seed.Point);
        var fieldTask = (await BodyAsync(draft, HttpStatusCode.Created)).GetProperty("taskId").GetGuid();
        using var workScope = JsonDocument.Parse(await db.Database.SqlQuery<string>($"""
            SELECT WorkScope AS [Value] FROM dbo.CrewTasks WHERE ProjectId={source.Project} AND Id={fieldTask}
            """).SingleAsync());
        var target = Assert.Single(workScope.RootElement.GetProperty("targets").EnumerateArray());
        Assert.Equal(seed.Recheck, target.GetProperty("sourceResultId").GetGuid());
        Assert.Equal(seed.Point, target.GetProperty("pointId").GetGuid());
        Assert.Equal(10.77, target.GetProperty("point").GetProperty("latitude").GetDouble());
        Assert.Equal(JsonValueKind.Null, target.GetProperty("reportId").ValueKind);
        using (var original = JsonDocument.Parse(seed.Payload))
            Assert.Equal(original.RootElement.GetProperty("evidenceRefs").GetRawText(),
                workScope.RootElement.GetProperty("evidence").GetRawText());

        // A Reporter-originated follow-up also stores its parent keys for internal linking.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks
            SET WorkScope=JSON_MODIFY(JSON_MODIFY(WorkScope,'$.targets[0].caseId',{Guid.NewGuid().ToString("D")}),
                '$.targets[0].reportId',{Guid.NewGuid().ToString("D")})
            WHERE ProjectId={source.Project} AND Id={fieldTask}
            """);
        var fieldPath = $"/api/v1/projects/{source.Project:D}/crew-tasks/{fieldTask:D}";
        Assert.False((await supervisor.GetFromJsonAsync<JsonElement>(fieldPath)).TryGetProperty("verificationTargets", out _));
        var field = await pm.GetFromJsonAsync<JsonElement>(fieldPath);
        var sourceTarget = Assert.Single(field.GetProperty("verificationTargets").EnumerateArray());
        Assert.Equal(2, sourceTarget.EnumerateObject().Count());
        Assert.Equal(seed.Recheck, sourceTarget.GetProperty("sourceResultId").GetGuid());
        Assert.Equal(seed.Point, sourceTarget.GetProperty("pointId").GetGuid());

        var newItem = Assert.Single(all, item => item.GetProperty("resultId").GetGuid() == seed.NewDefect);
        using var missingSeverity = await ReviewAsync(pm, $"{root}/{seed.NewDefect:D}/review",
            new { decision = "ACCEPT", reason = "Confirmed" }, Guid.NewGuid(), Tag(newItem));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingSeverity.StatusCode);
        var accepted = await ReviewResult(seed.NewDefect, new { decision = "ACCEPT", severity = "HIGH", reason = "Confirmed" });
        Assert.Equal("ACCEPTED", accepted.GetProperty("state").GetString());
        Assert.Equal("HIGH", accepted.GetProperty("severity").GetString());

        var observation = Assert.Single(all, item => item.GetProperty("resultId").GetGuid() == seed.Observation);
        var observationUrl = $"{root}/{seed.Observation:D}/review";
        var acceptKnown = new { decision = "ACCEPT", reason = "Preconfirmed severity" };
        var race = await Task.WhenAll(ReviewAsync(pm, observationUrl, acceptKnown, Guid.NewGuid(), Tag(observation)),
            ReviewAsync(otherPm, observationUrl, acceptKnown, Guid.NewGuid(), Tag(observation)));
        using var winner = Assert.Single(race, response => response.StatusCode == HttpStatusCode.OK);
        using var loser = Assert.Single(race, response => response.StatusCode == HttpStatusCode.PreconditionFailed);
        var known = await BodyAsync(winner);
        Assert.Equal("ACCEPTED", known.GetProperty("state").GetString());
        Assert.Equal("LOW", known.GetProperty("severity").GetString());
        var toNormal = await ReviewResult(seed.ToNormal, new { decision = "TO_NORMAL", severity = "MEDIUM", reason = "Needs repair" });
        Assert.Equal("TO_NORMAL", toNormal.GetProperty("state").GetString());
        Assert.Equal(seed.NormalDefect, toNormal.GetProperty("defectId").GetGuid());
        var supAfterReview = (await BodyAsync(await supervisor.GetAsync(path))).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { seed.Accepted, seed.NewDefect }.Order(),
            supAfterReview.Select(item => item.GetProperty("resultId").GetGuid()).Order());

        async Task<JsonElement> ReviewResult(Guid id, object input)
        {
            var item = Assert.Single(all, row => row.GetProperty("resultId").GetGuid() == id);
            using var response = await ReviewAsync(pm, $"{root}/{id:D}/review", input, Guid.NewGuid(), Tag(item));
            return await BodyAsync(response);
        }
    }

    private static async Task ApplyProposalAsync(RoadGuardDbContext db)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "planning", "development")))
            root = root.Parent;
        Assert.NotNull(root);

        foreach (string script in new[] { "RC4-BE-B1.schema.sql", "RC4-BE-B2.routes.sql", "RC4-BE-B2.schema.sql", "RC4-BE-B3.schema.sql" })
        {
            var ddl = await File.ReadAllTextAsync(Path.Combine(root.FullName, "planning", "development", script));
            await db.Database.ExecuteSqlRawAsync(ddl);
        }
        await FixedDefectCatalogFixture.SeedAsync(db);
    }

    private static async Task<Results> SeedResultsAsync(RoadGuardDbContext db, GenuineProtectedSource.Source source)
    {
        var now = DateTimeOffset.UtcNow;
        var ends = now.AddDays(1);
        var route = Guid.NewGuid();
        var otherRoute = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var task = Guid.NewGuid();
        var assignment = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(source.Crew, deviceId.ToString("D"));
        var device = OfflineDeviceRegistration.Register(Guid.NewGuid(), source.Project, source.Crew, deviceId, 1,
            UserRoleCode.RepairCrew, keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey, now);
        db.Add(device);
        await db.SaveChangesAsync();

        const string emptyObject = "{}";
        const string workScope = """{"defects":[],"targets":[],"evidence":[]}""";
        await CrewTaskRouteTestData.SeedRoute(db, source.Project, route, "original-route", [(source.Road, source.Route)]);
        var otherSections = await CrewTaskRouteTestData.SeedSections(db, source.Project);
        await CrewTaskRouteTestData.SeedRoute(db, source.Project, otherRoute, "other-route", otherSections);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ProjectFastTrackPolicyDrafts (Id, ProjectId, CreatedAt, CreatedBy, Definition)
                VALUES ({draft},{source.Project},{now},{source.Pm},{emptyObject});
            INSERT dbo.ProjectFastTrackPolicyRevisions (Id, ProjectId, DraftId, RevisionNo, EffectiveAt, PublishedBy, Methods)
                VALUES ({revision},{source.Project},{draft},1,{now},{source.Pm},'[]');
            INSERT dbo.ProjectFastTrackPolicyHeads (ProjectId, RevisionId) VALUES ({source.Project},{revision});
            INSERT dbo.CrewTasks (Id, ProjectId, RouteId, Kind, State, EndsAt, CreatedAt, CreatedBy, RouteSnapshot,
                WorkScope, AssignmentId, CrewId, RevisionId, AssignedAt, AcceptedAt, DeviceRegistrationId, DeviceId, SnapshotId, TimeAnchorId)
                VALUES ({task},{source.Project},{route},'SURVEY','COMPLETED',{ends},{now},{source.Pm},{emptyObject},
                    {workScope},{assignment},{source.Crew},{revision},{now},{now},
                    {device.Id},{deviceId},{Guid.NewGuid()},{Guid.NewGuid()});
            """);
        foreach (var code in FixedDefectCatalog.Codes)
        {
            var rule = JsonSerializer.Serialize(new ProjectFastTrackPolicyRule(code, "NORMAL_ONLY"), Json);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ProjectFastTrackPolicyRules (RevisionId, Code, Definition) VALUES ({revision},{code},{rule});
                """);
        }

        var capture = new { latitude = 10.77, longitude = 106.7, accuracyMeters = 8, capturedAt = now };
        var evidence = Enumerable.Range(0, 6).Select(_ => new { fileId = Guid.NewGuid(), sourceId = Guid.NewGuid() }).ToArray();
        var payload = JsonSerializer.Serialize(new
        {
            code = "POTHOLE",
            point = capture,
            measurements = new { lengthMm = 20, widthMm = 10, depthMm = 5, volumeM3 = "0.000001000", checklist = new { SAFE = true } },
            before = evidence.Take(3).Select(image => new { image.fileId, capture, captureOriginId = image.sourceId }),
            after = evidence.Skip(3).Select(image => new { image.fileId, capturedAt = now, captureOriginId = image.sourceId }),
            evidenceRefs = evidence,
            timing = new { dueAt = ends, finishedAt = now, receivedAt = now, workLate = false, syncLate = false, lateReason = (string?)null }
        }, Json);
        var accepted = Guid.NewGuid();
        var recheck = Guid.NewGuid();
        var newDefect = Guid.NewGuid();
        var observation = Guid.NewGuid();
        var toNormal = Guid.NewGuid();
        var normalDefect = Guid.NewGuid();
        var point = Guid.NewGuid();
        await InsertResult(accepted, Guid.NewGuid(), source.Defect, null, "ACCEPTED", "MEDIUM");
        await InsertResult(recheck, point, source.Defect, null, "PENDING_PM", "MEDIUM");
        await InsertResult(newDefect, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "PENDING_PM", null);
        await InsertResult(observation, Guid.NewGuid(), source.Defect, null, "PENDING_PM", null, "OBSERVATION");
        await InsertResult(toNormal, Guid.NewGuid(), normalDefect, Guid.NewGuid(), "PENDING_PM", null);
        return new(task, revision, accepted, recheck, newDefect, observation, toNormal, normalDefect, point, route, otherRoute, payload);

        Task InsertResult(Guid id, Guid pointId, Guid defectId, Guid? localDefectId, string state, string? severity, string kind = "FAST_TRACK") =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.CrewTaskResults (Id, ProjectId, TaskId, AssignmentId, Round, ClientResultId, PayloadHash, DefectId,
                    LocalDefectId, PointId, Kind, ResultJson, State, Severity, ReceivedAt)
                    VALUES ({id},{source.Project},{task},{assignment},1,{Guid.NewGuid()},{new string('a', 64)},{defectId},
                        {localDefectId},{pointId},{kind},{payload},{state},{severity},{now});
                """);
    }

    private static async Task<HttpResponseMessage> ReviewAsync(HttpClient client, string path, object input, Guid key, string tag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", key.ToString("D"));
        request.Headers.Add("If-Match", tag);
        return await client.SendAsync(request);
    }

    private static string Tag(JsonElement item) => $"\"{item.GetProperty("version").GetString()}\"";

    private static async Task<HttpResponseMessage> DraftRecheckAsync(HttpClient pm, Guid project, Guid route, Guid result, Guid point)
    {
        var input = new
        {
            kind = "FIELD",
            routeId = route,
            defectIds = Array.Empty<Guid>(),
            verificationTargets = new[] { new { pointId = point, sourceResultId = result } },
            endsAt = DateTimeOffset.UtcNow.AddDays(1)
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{project:D}/crew-tasks")
        {
            Content = JsonContent.Create(input)
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        return await pm.SendAsync(request);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, received {(int)response.StatusCode}: {raw}");
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }

    private sealed record Results(Guid Task, Guid Revision, Guid Accepted, Guid Recheck, Guid NewDefect, Guid Observation,
        Guid ToNormal, Guid NormalDefect, Guid Point, Guid Route, Guid OtherRoute, string Payload);
}
