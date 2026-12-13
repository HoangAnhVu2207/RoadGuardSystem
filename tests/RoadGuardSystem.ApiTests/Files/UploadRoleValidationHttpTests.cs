using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Inspections;
using RoadGuardSystem.Repositories.Storage;
using Xunit;

namespace RoadGuardSystem.ApiTests.Files;

[Collection(AuthenticationApiFixture.Name)]
public sealed class UploadRoleValidationHttpTests(AuthenticationSqlServerFixture sql)
{
    [Fact]
    public async Task ReporterBearerIsForbiddenWithoutInitiatingMultipartOrWritingRows()
    {
        var pm = await sql.CreateUserAsync($"upload-role-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"upload-role-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"upload-role-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"upload-role-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var scope = await H3FieldInspectionWorkflowHttpTests.Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id);
        var storage = DispatchProxy.Create<IUploadObjectStorage, StorageSpy>();
        var spy = (StorageSpy)(object)storage;
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<IUploadObjectStorage>();
            services.AddSingleton(storage);
        });
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await using var db = sql.CreateDbContext();
        var before = (Sessions: await db.UploadSessions.CountAsync(), Files: await db.Files.CountAsync());

        await Login(reporter.UserName!);
        using var denied = await Create();
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("access_forbidden", (await denied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(before.Sessions, await db.UploadSessions.CountAsync());
        Assert.Equal(before.Files, await db.Files.CountAsync());
        Assert.Empty(spy.Calls);

        await Login(pm.UserName!);
        using var created = await Create();
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(before.Sessions + 1, await db.UploadSessions.CountAsync());
        Assert.Equal(before.Files + 1, await db.Files.CountAsync());
        // The existing flow contacts storage when the client requests part URLs.
        Assert.Empty(spy.Calls);

        async Task Login(string username)
        {
            using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
            {
                email = AuthenticationSqlServerFixture.EmailFor(username),
                password = "Current1!"
            });
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        }

        async Task<HttpResponseMessage> Create()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/uploads")
            {
                Content = JsonContent.Create(new
                {
                    purpose = "DOCUMENT",
                    projectId = scope.Project,
                    fileName = "role-validation.pdf",
                    mediaType = "application/pdf",
                    sizeBytes = 100,
                    checksumSha256 = new string('a', 64)
                })
            };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            return await client.SendAsync(request);
        }
    }

    public class StorageSpy : DispatchProxy
    {
        public List<string> Calls { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var method = targetMethod!.Name;
            Calls.Add(method);
            return method == nameof(IUploadObjectStorage.InitiateAsync)
                ? Task.FromResult("fixture-multipart-id")
                : throw new InvalidOperationException($"Unexpected storage call {method}.");
        }
    }
}
