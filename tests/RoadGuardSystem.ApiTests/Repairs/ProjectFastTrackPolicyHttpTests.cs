using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Repairs;

[Collection(AuthenticationApiFixture.Name)]
public sealed class ProjectFastTrackPolicyHttpTests(AuthenticationSqlServerFixture fixture)
{
    private static readonly DateOnly Since = new(2000, 1, 1);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnauthenticatedChallengeUsesThePolicyContract(bool expiredCookie)
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/projects/{Guid.NewGuid()}/fast-track-policies/current");
        if (expiredCookie) request.Headers.TryAddWithoutValidation("Cookie", "__Host-RoadGuardSession=invalid");
        using var response = await client.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "unauthenticated");

        using var legacy = await client.GetAsync($"/api/v1/projects/{Guid.NewGuid()}/repair-policies/revisions/{Guid.NewGuid()}");
        await AssertProblem(legacy, HttpStatusCode.Unauthorized, "auth_unauthorized");
    }

    [Fact]
    public async Task CreateRequiresAUuidAndRejectsUnknownMembers()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        var (project, pm) = await Seed(factory);
        using var client = pm;
        using var missing = await client.PostAsJsonAsync(project + "/drafts", Policy());
        await AssertProblem(missing, HttpStatusCode.PreconditionRequired, "precondition_required");

        using var badKey = new HttpRequestMessage(HttpMethod.Post, project + "/drafts") { Content = JsonContent.Create(Policy()) };
        badKey.Headers.Add("Idempotency-Key", "not-a-uuid");
        using var response = await client.SendAsync(badKey);
        await AssertProblem(response, HttpStatusCode.BadRequest, "validation_error");

        var policy = Policy();
        using var unknownField = await Send(client, project + "/drafts",
            new { policy.BaseRevisionId, policy.Rules, policy.Methods, extra = "not in W03" }, "unknown-field");
        await AssertProblem(unknownField, HttpStatusCode.BadRequest, "validation_error");
        using var missingRule = await Send(client, project + "/drafts", policy with { Rules = policy.Rules.Skip(1).ToArray() }, "missing-rule");
        await AssertProblem(missingRule, HttpStatusCode.UnprocessableEntity, "invalid_policy");
    }

    [Fact]
    public async Task ExpiredPolicyRetainsTheHeadAndHistoricalRevision()
    {
        var clock = new PolicyTestClock(DateTimeOffset.UtcNow);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString,
            configureTestServices: services => services.AddSingleton<TimeProvider>(clock));
        var (project, manager) = await Seed(factory);
        using var pm = manager;
        var until = clock.GetUtcNow().AddMinutes(2);
        var issued = await CreateAndPublish(pm, project, null, "until", until);

        var first = await pm.GetFromJsonAsync<JsonElement>(project + "/current");
        Assert.True(first.GetProperty("ready").GetBoolean());
        clock.Now = until;
        var expired = await pm.GetFromJsonAsync<JsonElement>(project + "/current");
        Assert.False(expired.GetProperty("ready").GetBoolean());
        Assert.Equal(JsonValueKind.Null, expired.GetProperty("current").ValueKind);
        Assert.Equal(issued, expired.GetProperty("headRevisionId").GetGuid());
        Assert.Empty(expired.GetProperty("missingCodes").EnumerateArray());
        Assert.NotEqual(first.GetProperty("version").GetString(), expired.GetProperty("version").GetString());
        var history = await pm.GetFromJsonAsync<JsonElement>(project + $"/revisions/{issued}");
        Assert.Equal(until, history.GetProperty("validUntil").GetDateTimeOffset());
    }

    [Fact]
    public async Task CurrentReturnsAnUnconfiguredProjectAndRejectsOtherRolesOrProjects()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        var (project, manager) = await Seed(factory);
        using var pm = manager;
        var outsider = await fixture.CreateUserAsync($"b1-outsider-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var supervisor = await fixture.CreateUserAsync($"b1-sup-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        using var other = await WebCookieTestClient.Login(factory, outsider.Email!);
        using var sup = await WebCookieTestClient.Login(factory, supervisor.Email!);
        using var response = await pm.GetAsync(project + "/current");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(payload.GetProperty("ready").GetBoolean());
        Assert.Equal(6, payload.GetProperty("missingCodes").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("current").ValueKind);
        Assert.False(payload.GetProperty("editLocked").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(project + "/current")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sup.GetAsync(project + "/current")).StatusCode);
    }

    [Fact]
    public async Task PublishRequiresTheDraftVersionAndIsDurableAndIdempotent()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        var (project, manager) = await Seed(factory);
        using var pm = manager;
        using var create = await Send(pm, project + "/drafts", Policy(), "draft");
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("draftId").GetGuid();
        using var read = await pm.GetAsync(project + $"/drafts/{draft}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var tag = read.Headers.ETag!.ToString();
        var path = project + $"/drafts/{draft}/publish";
        var request = new { baseRevisionId = (Guid?)null, reason = "Publish baseline" };
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await Send(pm, path, request, "publish")).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Send(pm, path, request, "publish", "\"stale\"")).StatusCode);
        using var published = await Send(pm, path, request, "publish", tag);
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var issued = (await published.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revisionId").GetGuid();
        using var replay = await Send(pm, path, request, "publish", tag);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(issued, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revisionId").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(pm, path, new { baseRevisionId = (Guid?)null, reason = "Other reason" }, "publish", tag)).StatusCode);
        var current = await pm.GetFromJsonAsync<JsonElement>(project + "/current");
        Assert.True(current.GetProperty("ready").GetBoolean());
        Assert.Equal(issued, current.GetProperty("headRevisionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, current.GetProperty("latestDraftId").ValueKind);
        var supervisor = await fixture.CreateUserAsync($"b1-history-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        using var sup = await WebCookieTestClient.Login(factory, supervisor.Email!);
        Assert.Equal(HttpStatusCode.Forbidden, (await sup.GetAsync(project + $"/drafts/{draft}")).StatusCode);
        var historical = await sup.GetFromJsonAsync<JsonElement>(project + $"/revisions/{issued}");
        Assert.Equal(6, historical.GetProperty("rules").GetArrayLength());
    }

    [Fact]
    public async Task ConcurrentPublishesFromTheSameHeadAllocateOnlyOneRevision()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        var (project, manager) = await Seed(factory);
        using var pm = manager;
        async Task<(string Path, string Version)> Draft(string key)
        {
            using var created = await Send(pm, project + "/drafts", Policy(), key);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("draftId").GetGuid();
            using var get = await pm.GetAsync(project + $"/drafts/{id}");
            return (project + $"/drafts/{id}/publish", get.Headers.ETag!.ToString());
        }

        var a = await Draft("a");
        var b = await Draft("b");
        var body = new { baseRevisionId = (Guid?)null, reason = "Publish" };
        var responses = await Task.WhenAll(Send(pm, a.Path, body, "a", a.Version), Send(pm, b.Path, body, "b", b.Version));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            var rejected = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal("stale_policy", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            var current = await pm.GetFromJsonAsync<JsonElement>(project + "/current");
            Assert.Equal(1, current.GetProperty("current").GetProperty("revisionNo").GetInt32());
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task PendingCrewSyncKeepsItsRevisionWhileProjectPublishesAndAssignsTheNextRevision()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        var (project, manager) = await Seed(factory);
        using var pm = manager;
        var projectId = Guid.Parse(project.Split('/')[4]);
        var v1 = await CreateAndPublish(pm, project, null, "baseline");
        await using var db = fixture.CreateDbContext();
        var task = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var assigned = await ProjectFastTrackPolicyPins.AssignAsync(db, projectId, task, v1, now, default);
            Assert.Null(assigned.Code);
            Assert.Equal(v1, assigned.Revision!.RevisionId);
            await tx.CommitAsync();
        }

        var current = await pm.GetFromJsonAsync<JsonElement>(project + "/current");
        Assert.True(current.GetProperty("ready").GetBoolean());
        Assert.False(current.GetProperty("editLocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, current.GetProperty("lockReason").ValueKind);
        var legacyPath = project.Replace("/fast-track-policies", "/repair-policies", StringComparison.Ordinal) + "/drafts";
        var legacy = new RepairPolicyDefinitionInput("POTHOLE", "old", [], [], "Legacy write");
        using var lockedLegacy = await Send(pm, legacyPath, legacy, "legacy-write");
        await AssertProblem(lockedLegacy, HttpStatusCode.Conflict, "policy_in_use");

        var v2 = await CreateAndPublish(pm, project, v1, "v2");
        Assert.NotEqual(v1, v2);
        Assert.Equal(v1, (await ProjectFastTrackPolicyPins.ReadAsync(db, projectId, task, default))!.RevisionId);
        await using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var rejected = await ProjectFastTrackPolicyPins.AssignAsync(db, projectId, Guid.NewGuid(), v1, now.AddDays(2), default);
            Assert.Equal("stale_policy", rejected.Code);
            var next = await ProjectFastTrackPolicyPins.AssignAsync(db, projectId, Guid.NewGuid(), v2, now.AddDays(2), default);
            Assert.Null(next.Code);
            Assert.Equal(v2, next.Revision!.RevisionId);
            await tx.RollbackAsync();
        }
    }

    [Fact]
    public async Task ConcurrentPublishAlwaysSucceedsAndAssignmentEitherPinsOldRevisionOrRefreshes()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        var (project, manager) = await Seed(factory);
        using var pm = manager;
        var projectId = Guid.Parse(project.Split('/')[4]);
        var v1 = await CreateAndPublish(pm, project, null, "race-baseline");
        using var draft = await Send(pm, project + "/drafts", Policy(v1), "race-draft");
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var draftId = (await draft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("draftId").GetGuid();
        var tag = draft.Headers.ETag!.ToString();
        var body = new { baseRevisionId = (Guid?)v1, reason = "Race V2" };
        var task = Guid.NewGuid();

        async Task<ProjectFastTrackPolicyPins.PinResult> Assign()
        {
            await using var db = fixture.CreateDbContext();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var pin = await ProjectFastTrackPolicyPins.AssignAsync(db, projectId, task, v1, DateTimeOffset.UtcNow, default);
            await tx.CommitAsync();
            return pin;
        }

        var assignment = Assign();
        using var publication = await Send(pm, project + $"/drafts/{draftId}/publish", body, "race-publish", tag);
        var outcome = await assignment;
        await using var readDb = fixture.CreateDbContext();
        Assert.Equal(HttpStatusCode.Created, publication.StatusCode);
        if (outcome.Code is not null)
        {
            Assert.Equal("stale_policy", outcome.Code);
            Assert.Null(await ProjectFastTrackPolicyPins.ReadAsync(readDb, projectId, task, default));
        }
        else
        {
            Assert.Equal(v1, (await ProjectFastTrackPolicyPins.ReadAsync(readDb, projectId, task, default))!.RevisionId);
        }
    }

    [Fact]
    public async Task FailedSixthRuleInsertRollsBackRevisionHeadAndReceipt()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        var (project, manager) = await Seed(factory);
        using var pm = manager;
        var projectId = Guid.Parse(project.Split('/')[4]);
        using var created = await Send(pm, project + "/drafts", Policy(), "rollback-draft");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var draftId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("draftId").GetGuid();
        var path = project + $"/drafts/{draftId}/publish";
        var body = new { baseRevisionId = (Guid?)null, reason = "Verify atomicity" };
        var tag = created.Headers.ETag!.ToString();
        await using var db = fixture.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER dbo.TR_ProjectFastTrackRules_TestFailure ON dbo.ProjectFastTrackPolicyRules AFTER INSERT AS
            BEGIN
              IF EXISTS (SELECT 1 FROM inserted WHERE Code = 'TRANSVERSE_CRACK')
                 THROW 51000, 'Fixture simulated rule insert failure', 1;
            END
            """);
        try
        {
            using var failure = await Send(pm, path, body, "rollback-publish", tag);
            Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.TR_ProjectFastTrackRules_TestFailure");
        }

        var current = await pm.GetFromJsonAsync<JsonElement>(project + "/current");
        Assert.Equal(JsonValueKind.Null, current.GetProperty("headRevisionId").ValueKind);
        Assert.Equal(draftId, current.GetProperty("latestDraftId").GetGuid());
        Assert.False(await db.IdempotencyRecords.AnyAsync(row => row.ProjectId == projectId &&
            row.IdempotencyKey == TestKey("rollback-publish")));
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.ProjectFastTrackPolicyRevisions WHERE ProjectId = {projectId}
            """).SingleAsync());
        using var replayAfterRecovery = await Send(pm, path, body, "rollback-publish", tag);
        Assert.Equal(HttpStatusCode.Created, replayAfterRecovery.StatusCode);
    }

    private static async Task<Guid> CreateAndPublish(HttpClient pm, string project, Guid? basis, string key, DateTimeOffset? validUntil = null)
    {
        using var create = await Send(pm, project + "/drafts", Policy(basis) with { ValidUntil = validUntil }, key + "-draft");
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draftId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("draftId").GetGuid();
        using var publication = await Send(pm, project + $"/drafts/{draftId}/publish",
            new { baseRevisionId = basis, reason = "Install baseline" }, key + "-publish", create.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.Created, publication.StatusCode);
        return (await publication.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revisionId").GetGuid();
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.True(Guid.TryParse(problem.GetProperty("correlationId").GetString(), out _));
    }

    private async Task<(string Path, HttpClient Pm)> Seed(AuthenticationWebApplicationFactory factory)
    {
        var actor = await fixture.CreateUserAsync($"b1-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "B1 project", null, null, null, null, DateTimeOffset.UtcNow);
        await using var db = fixture.CreateDbContext();
        if (await db.Database.SqlQueryRaw<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.ProjectFastTrackPolicyPins', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]").SingleAsync() == 0)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(SchemaPath()));
            await tx.CommitAsync();
        }
        await FixedDefectCatalogFixture.SeedAsync(db);
        db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, actor.Id, Since));
        await db.SaveChangesAsync();
        return ($"/api/v1/projects/{project.Id}/fast-track-policies", await WebCookieTestClient.Login(factory, actor.Email!));
    }

    private static string SchemaPath([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../../planning/development/RC4-BE-B1.schema.sql"));

    private static ProjectFastTrackPolicyDraftRequest Policy(Guid? basis = null) => new(basis,
        [new("ALLIGATOR_CRACK", "NORMAL_ONLY"), new("LONGITUDINAL_CRACK", "NORMAL_ONLY"),
         new("OBLIQUE_CRACK", "NORMAL_ONLY"), new("POTHOLE", "NORMAL_ONLY"),
         new("REPAIR_PATCH", "OBSERVE"), new("TRANSVERSE_CRACK", "NORMAL_ONLY")], []);

    private static async Task<HttpResponseMessage> Send(HttpClient client, string path, object body, string key, string? version = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", path.Contains("/fast-track-policies/", StringComparison.Ordinal) ? TestKey(key) : key);
        if (version is not null) request.Headers.IfMatch.ParseAdd(version);
        return await client.SendAsync(request);
    }

    private static string TestKey(string label) => new Guid(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(label)).AsSpan(0, 16)).ToString("D");

    private sealed class PolicyTestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
