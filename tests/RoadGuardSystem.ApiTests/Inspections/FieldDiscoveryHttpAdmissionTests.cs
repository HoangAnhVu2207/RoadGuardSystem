using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

[Collection(AuthenticationApiFixture.Name)]
public sealed class FieldDiscoveryHttpAdmissionTests(AuthenticationSqlServerFixture fixture)
{
    private const string Password = "Current1!";
    private static string DraftPath => $"/api/v1/projects/{Guid.NewGuid()}/field-inspection-tasks/{Guid.NewGuid()}/observations";
    private static string SubmitPath => $"/api/v1/projects/{Guid.NewGuid()}/field-observations/{Guid.NewGuid()}/submissions";

    [Fact]
    public async Task AnonymousRequestCannotCreateObservation()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync(DraftPath, new { clientObservationId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.PreconditionRequired, "precondition_required")]
    [InlineData("W/\"AQIDBAUGBwg=\"", HttpStatusCode.BadRequest, "validation_error")]
    [InlineData("\"AQIDBA==\"", HttpStatusCode.BadRequest, "validation_error")]
    public async Task CrewSubmissionRequiresStrongRowVersion(string? ifMatch, HttpStatusCode status, string code)
    {
        var crew = await fixture.CreateUserAsync($"discovery-crew-{Guid.NewGuid():N}", Password, UserRoleCode.RepairCrew);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { crew.Email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("Idempotency-Key", "discovery-admission-test");
        if (ifMatch is not null) client.DefaultRequestHeaders.TryAddWithoutValidation("If-Match", ifMatch);
        using var response = await client.PostAsJsonAsync(SubmitPath, new
        {
            originId = Guid.NewGuid(),
            description = "Road edge damage",
            defectTypeCode = "FIELD_TEST",
            severity = 1,
            observedAt = DateTimeOffset.UtcNow,
            evidence = new[] { new { fileId = Guid.NewGuid(), checksumSha256 = new string('a', 64) } }
        });
        await AssertProblemAsync(response, status, code);
    }

    [Fact]
    public async Task WebSessionDecisionRequiresCsrf()
    {
        var manager = await fixture.CreateUserAsync($"discovery-pm-{Guid.NewGuid():N}", Password, UserRoleCode.ProjectManager);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        using var csrf = await client.GetAsync("/api/v1/auth/web/csrf");
        Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
        var requestToken = (await csrf.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestToken").GetString();
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", requestToken);
        using var login = await client.PostAsJsonAsync("/api/v1/auth/web/login", new { manager.Email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("Idempotency-Key", "discovery-cookie-test");
        client.DefaultRequestHeaders.TryAddWithoutValidation("If-Match", "\"AQIDBAUGBwg=\"");
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/projects/{Guid.NewGuid()}/field-observations/{Guid.NewGuid()}/decisions",
            new { originId = Guid.NewGuid(), decision = "REJECT", reason = "Existing patch is intact" });
        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "csrf_failed");
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }
}
