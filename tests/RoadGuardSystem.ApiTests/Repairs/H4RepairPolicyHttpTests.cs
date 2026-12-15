using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.ApiTests.Infrastructure;
using Xunit;

namespace RoadGuardSystem.ApiTests.Repairs;

[Collection(AuthenticationApiFixture.Name)]
public sealed class H4RepairPolicyHttpTests(AuthenticationSqlServerFixture fixture)
{
    [Fact]
    public async Task PublishRequiresEveryExactActiveCodeAndCanRetryAfterCatalogIsComplete()
    {
        var isolated = new AuthenticationSqlServerFixture();
        await isolated.InitializeAsync();
        try
        {
            var actor = await isolated.CreateUserAsync("catalog-publisher", "Current1!", UserRoleCode.ProjectManager);
            var otherPm = await isolated.CreateUserAsync("catalog-other-pm", "Current1!", UserRoleCode.ProjectManager);
            var project = Project.Create(Guid.NewGuid(), "CATALOG", "Catalog publish guard", null, null, null, null, DateTimeOffset.UtcNow);
            await using var db = isolated.CreateDbContext();
            db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, actor.Id, new(2000, 1, 1)));
            db.DefectTypes.AddRange(
                DefectType.Create("ALLIGATOR_CRACK", "Alligator"),
                DefectType.Create("LONGITUDINAL_CRACK", "Longitudinal"),
                DefectType.Create("OBLIQUE_CRACK", "Oblique"),
                DefectType.Create("POTHOLE", "Pothole"),
                DefectType.Create("REPAIR_PATCH", "Patch"),
                DefectType.Create("CRACK", "Active historical code"));
            await db.SaveChangesAsync();

            await using var factory = new AuthenticationWebApplicationFactory(isolated.ConnectionString);
            using var client = await WebCookieTestClient.Login(factory, actor.Email!);
            using var outOfScope = await WebCookieTestClient.Login(factory, otherPm.Email!);
            var root = $"/api/v1/projects/{project.Id}/repair-policies";
            var definition = new RepairPolicyDefinitionInput("POTHOLE", "catalog-v1", [], [], "Create draft");
            client.DefaultRequestHeaders.Add("Idempotency-Key", "catalog-draft");
            using var created = await client.PostAsJsonAsync(root + "/drafts", definition);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var draft = (await created.Content.ReadFromJsonAsync<RepairPolicyView>())!;
            var publishPath = root + $"/drafts/{draft.Id}/publish";
            var publish = new RepairPolicyReasonInput("Publish draft");
            foreach (var caller in new[] { client, outOfScope })
            {
                caller.DefaultRequestHeaders.Remove("Idempotency-Key");
                caller.DefaultRequestHeaders.Add("Idempotency-Key", "catalog-publish");
                caller.DefaultRequestHeaders.IfMatch.Add(created.Headers.ETag!);
            }

            using var forbidden = await outOfScope.PostAsJsonAsync(publishPath, publish);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

            await AssertCatalogMismatch();
            var lowerCase = DefectType.Create("transverse_crack", "Wrong casing");
            db.Add(lowerCase);
            await db.SaveChangesAsync();
            await AssertCatalogMismatch();

            db.Remove(lowerCase);
            await db.SaveChangesAsync();
            var transverse = DefectType.Create("TRANSVERSE_CRACK", "Transverse", isActive: false);
            db.Add(transverse);
            await db.SaveChangesAsync();
            await AssertCatalogMismatch();

            var unchanged = (await client.GetFromJsonAsync<RepairPolicyView>(root + $"/drafts/{draft.Id}"))!;
            Assert.Equal(draft.Version, unchanged.Version);
            Assert.Equal("DRAFT", unchanged.State);
            Assert.False(await db.Set<RepairPolicyRevision>().AnyAsync(row => row.ProjectId == project.Id));
            Assert.False(await db.AuditLogs.AnyAsync(row => row.ActorUserId == actor.Id && row.EventType == "repair_policy_publish"));
            Assert.False(await db.IdempotencyRecords.AnyAsync(row => row.ProjectId == project.Id && row.IdempotencyKey == "catalog-publish"));

            transverse.Update(transverse.Name, null, true);
            await db.SaveChangesAsync();
            using var published = await client.PostAsJsonAsync(publishPath, publish);
            Assert.Equal(HttpStatusCode.Created, published.StatusCode);
            var revision = (await published.Content.ReadFromJsonAsync<RepairPolicyView>())!;

            transverse.Update(transverse.Name, null, false);
            await db.SaveChangesAsync();
            using var replay = await client.PostAsJsonAsync(publishPath, publish);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(revision.Id, (await replay.Content.ReadFromJsonAsync<RepairPolicyView>())!.Id);
            Assert.Equal(1, await db.Set<RepairPolicyRevision>().CountAsync(row => row.ProjectId == project.Id));

            async Task AssertCatalogMismatch()
            {
                using var response = await client.PostAsJsonAsync(publishPath, publish);
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                Assert.Equal("catalog_mismatch", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            }
        }
        finally { await isolated.DisposeAsync(); }
    }

    [Fact]
    public async Task CurrentPmHttpDraftPublishRevokeAndProtectedReplayUseProductionPolicy()
    {
        var actor = await fixture.CreateUserAsync("policy-http-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString(), "policy HTTP", null, null, null, null, DateTimeOffset.UtcNow);
        var type = DefectType.Create("PH" + Guid.NewGuid().ToString("N"), "controlled policy");
        await using (var db = fixture.CreateDbContext())
        {
            await RoadGuardSystem.TestFixtures.FixedDefectCatalogFixture.SeedAsync(db);
            db.AddRange(project, type, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, actor.Id, new(2000, 1, 1)));
            await db.SaveChangesAsync();
        }
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = actor.Email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", (await login.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("accessToken").GetString());
        var root = $"/api/v1/projects/{project.Id}/repair-policies";
        var definition = new RepairPolicyDefinitionInput(type.Code, "http-v1", [], [], "explicit NOT_CONFIGURED fixture");
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.PostAsJsonAsync(root + "/drafts", definition)).StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", "draft-" + project.Id);
        var response = await client.PostAsJsonAsync(root + "/drafts", definition);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var draft = (await response.Content.ReadFromJsonAsync<RepairPolicyView>())!;
        Assert.Equal(definition.Reason, draft.DraftChangeReason);
        Assert.Null(draft.PublishReason);
        Assert.Equal('"' + draft.Version + '"', response.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(root + "/drafts", definition)).StatusCode);
        client.DefaultRequestHeaders.Remove("Idempotency-Key"); client.DefaultRequestHeaders.Add("Idempotency-Key", "publish-" + project.Id);
        client.DefaultRequestHeaders.IfMatch.Add(new EntityTagHeaderValue('"' + draft.Version + '"'));
        response = await client.PostAsJsonAsync(root + $"/drafts/{draft.Id}/publish", new RepairPolicyReasonInput("publish exact draft"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var revision = (await response.Content.ReadFromJsonAsync<RepairPolicyView>())!;
        Assert.Empty(revision.Measurements); Assert.Equal("PUBLISHED", revision.State);
        Assert.Equal("publish exact draft", revision.PublishReason);
        Assert.Equal("", revision.Reason);
        Assert.Null(revision.RevokeReason);
        var revisionPath = root + $"/revisions/{revision.Id}";
        var published = await client.GetAsync(revisionPath);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        Assert.Equal(response.Headers.ETag, published.Headers.ETag);
        Assert.Equal(revision.PublishReason, (await published.Content.ReadFromJsonAsync<RepairPolicyView>())!.PublishReason);
        client.DefaultRequestHeaders.IfMatch.Clear(); client.DefaultRequestHeaders.IfMatch.Add(new('"' + revision.Version + '"'));
        client.DefaultRequestHeaders.Remove("Idempotency-Key"); client.DefaultRequestHeaders.Add("Idempotency-Key", "revoke-" + project.Id);
        var revokePath = root + $"/revisions/{revision.Id}/revoke";
        var revoked = await client.PostAsJsonAsync(revokePath, new RepairPolicyReasonInput("withdraw"));
        Assert.Equal(HttpStatusCode.Created, revoked.StatusCode);
        Assert.NotEqual(published.Headers.ETag, revoked.Headers.ETag);
        var reloaded = await client.GetAsync(revisionPath);
        Assert.Equal(HttpStatusCode.OK, reloaded.StatusCode);
        Assert.Equal(revoked.Headers.ETag, reloaded.Headers.ETag);
        var readback = (await reloaded.Content.ReadFromJsonAsync<RepairPolicyView>())!;
        Assert.Equal("publish exact draft", readback.PublishReason);
        Assert.Equal("withdraw", readback.RevokeReason);
        Assert.Equal("withdraw", readback.Reason);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(revokePath, new RepairPolicyReasonInput("withdraw"))).StatusCode);
        await using (var db = fixture.CreateDbContext())
        {
            var member = await db.ProjectMembers.SingleAsync(row => row.ProjectId == project.Id && row.UserId == actor.Id);
            member.Status = ProjectMemberStatus.Ended; await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(revokePath, new RepairPolicyReasonInput("withdraw"))).StatusCode);
    }
}
