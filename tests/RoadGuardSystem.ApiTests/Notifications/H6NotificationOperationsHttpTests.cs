using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.DTOs.Messaging;
using Xunit;

namespace RoadGuardSystem.ApiTests.Notifications;

[Collection(AuthenticationApiFixture.Name)]
public sealed class H6NotificationOperationsHttpTests(AuthenticationSqlServerFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    [Fact]
    public async Task CurrentOwnerReadsProtectedScopeAndClockPageWhileOutsiderAndRevokedMemberAreDenied()
    {
        var owner = await fixture.CreateUserAsync("h6-ops-owner-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        var outsider = await fixture.CreateUserAsync("h6-ops-other-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Notification scope", null, null, null, null, now);
        var membership = new ProjectMember
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            UserId = owner.Id,
            RoleCode = UserRoleCode.ProjectManager,
            Status = ProjectMemberStatus.Active,
            ValidFrom = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1),
            IsPrimary = true
        };
        var notification = Notification.Create(Guid.NewGuid(), owner.Id, "Project", project.Id,
            "PROJECT_SCOPE", "Current project", "Current project notification", now);
        var first = DeadlineClock.Create(Guid.NewGuid(), project.Id, DeadlineClockKind.ProjectManagerReview,
            Guid.NewGuid(), Guid.NewGuid(), now.AddHours(-2));
        var second = DeadlineClock.Create(Guid.NewGuid(), project.Id, DeadlineClockKind.ProjectManagerReview,
            Guid.NewGuid(), Guid.NewGuid(), now.AddHours(-1));
        await using (var db = fixture.CreateDbContext())
        {
            db.AddRange(project, membership, notification, first, second);
            await db.SaveChangesAsync();
        }
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = factory.CreateClient(); using var outsiderClient = factory.CreateClient();
        Assert.NotNull(owner.Email); Assert.NotNull(outsider.Email);
        await Login(ownerClient, owner.Email); await Login(outsiderClient, outsider.Email);
        var scopePath = $"/api/v1/notifications/{notification.Id}/scope";
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(scopePath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerClient.GetAsync($"/api/v1/notifications/{Guid.NewGuid()}/scope")).StatusCode);
        var scopeResponse = await ownerClient.GetAsync(scopePath);
        Assert.Equal(HttpStatusCode.OK, scopeResponse.StatusCode);
        var scope = await scopeResponse.Content.ReadFromJsonAsync<H6NotificationScopeDto>();
        Assert.NotNull(scope); Assert.Equal(project.Id, scope.ProjectId); Assert.Equal("PROJECT", scope.Classification);
        Assert.Equal("UNKNOWN", scope.Priority);
        Assert.Equal("MANDATORY_DEADLINE_V1", scope.PriorityPolicy);
        Assert.Equal("DEADLINE_SOURCE_INCOMPLETE", scope.PriorityReasonCode);
        var detail = await ownerClient.GetFromJsonAsync<NotificationDto>($"/api/v1/notifications/{notification.Id}");
        Assert.NotNull(detail);
        Assert.Equal(scope.Priority, detail.Priority);
        var inbox = await ownerClient.GetFromJsonAsync<NotificationPageDto>("/api/v1/notifications");
        Assert.NotNull(inbox);
        var row = Assert.Single(inbox.Items, item => item.Id == notification.Id);
        Assert.Equal(detail.Priority, row.Priority);
        Assert.Equal(detail.PriorityReasonCode, row.PriorityReasonCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsiderClient.GetAsync(scopePath)).StatusCode);
        var ops = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/operations?projectId={project.Id}&sort=oldest");
        Assert.Equal(1, ops.GetProperty("unreadCount").GetInt32());
        using var forbidden = new HttpRequestMessage(HttpMethod.Post, "/api/v1/notifications/read-batch")
        {
            Content = JsonContent.Create(new { through = now, projectId = project.Id })
        };
        forbidden.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.SendAsync(forbidden)).StatusCode);
        var clocksPath = $"/api/v1/projects/{project.Id}/clocks";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(clocksPath)).StatusCode);
        foreach (var suffix in new[] { "?limit=0", "?limit=101", "?cursor=not-json", "?cursor=" + new string('x', 1025) })
        {
            var invalid = await ownerClient.GetAsync(clocksPath + suffix);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("validation_error", (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        var page = await (await ownerClient.GetAsync(clocksPath + "?limit=1")).Content.ReadFromJsonAsync<H6ClockPage>();
        Assert.NotNull(page); Assert.Equal("READY", page.Status); Assert.Single(page.Items); Assert.NotNull(page.Continuation);
        var cursor = Uri.EscapeDataString(JsonSerializer.Serialize(page.Continuation, Json));
        var secondPage = await (await ownerClient.GetAsync(clocksPath + "?limit=1&cursor=" + cursor)).Content.ReadFromJsonAsync<H6ClockPage>();
        Assert.NotNull(secondPage); Assert.Single(secondPage.Items);
        Assert.NotEqual(page.Items[0].Id, secondPage.Items[0].Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(clocksPath)).StatusCode);
        await using (var db = fixture.CreateDbContext())
            await db.ProjectMembers.Where(row => row.Id == membership.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, ProjectMemberStatus.Ended));
        var revokedScope = await ownerClient.GetAsync(scopePath);
        Assert.Equal(HttpStatusCode.NotFound, revokedScope.StatusCode);
        var deniedBody = await revokedScope.Content.ReadAsStringAsync();
        Assert.DoesNotContain(project.Id.ToString(), deniedBody, StringComparison.OrdinalIgnoreCase);
        // ProblemDetails.instance may echo the identifier supplied by this caller.
        // Sensitive resolved content must not be returned with the denial.
        Assert.DoesNotContain(notification.Title, deniedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(notification.Body, deniedBody, StringComparison.Ordinal);
        await using (var check = fixture.CreateDbContext())
        {
            var persisted = await check.Notifications.AsNoTracking().SingleAsync(n => n.Id == notification.Id);
            Assert.Null(persisted.ReadAt);
            Assert.Equal(notification.Title, persisted.Title); Assert.Equal(notification.Body, persisted.Body);
            Assert.Equal(2, await check.Set<DeadlineClock>().CountAsync(c => c.ProjectId == project.Id));
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await ownerClient.GetAsync(clocksPath)).StatusCode);
    }

    [Fact]
    public async Task WebInboxFiltersByLiveProjectRecipientReadAndTimeBeforeSlicing()
    {
        var owner = await fixture.CreateUserAsync("inbox-owner-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        var other = await fixture.CreateUserAsync("inbox-other-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(Guid.NewGuid(), "INBOX-" + Guid.NewGuid().ToString("N"), "Đường Đặng", null, null, null, null, now);
        var secret = Project.Create(Guid.NewGuid(), "INBOX-" + Guid.NewGuid().ToString("N"), "Đường Đặng ngoài quyền", null, null, null, null, now);
        var membership = new ProjectMember
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            UserId = owner.Id,
            RoleCode = UserRoleCode.ProjectManager,
            Status = ProjectMemberStatus.Active,
            ValidFrom = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1),
            IsPrimary = true
        };
        var teammate = new ProjectMember
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            UserId = other.Id,
            RoleCode = UserRoleCode.ProjectManager,
            Status = ProjectMemberStatus.Active,
            ValidFrom = membership.ValidFrom
        };
        Notification Notice(Guid recipient, Guid source, string message, int hours) =>
            Notification.Create(Guid.NewGuid(), recipient, "Project", source, "SEARCH_" + Guid.NewGuid().ToString("N"),
                "Tiêu đề", message, now.AddHours(hours));
        var newest = Notice(owner.Id, project.Id, "Mới nhất", -1);
        var middle = Notice(owner.Id, project.Id, "Thông báo tiếp theo", -2);
        var oldest = Notice(owner.Id, project.Id, "Chỉ ở cuối: Đổi bề rộng", -3);
        var read = Notice(owner.Id, project.Id, "Đã đọc", -1);
        read.MarkRead(now);
        var wrongRecipient = Notice(other.Id, project.Id, "Đổi bề rộng thành viên khác", -1);
        var wrongProject = Notice(owner.Id, secret.Id, "Đổi bề rộng ngoài phạm vi", -1);
        await using (var db = fixture.CreateDbContext())
        {
            db.AddRange(project, secret, membership, teammate, newest, middle, oldest, read, wrongRecipient, wrongProject);
            await db.SaveChangesAsync();
        }
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = await WebCookieTestClient.Login(factory, owner.Email!);
        using var otherClient = await WebCookieTestClient.Login(factory, other.Email!);

        const string endpoint = "/api/v1/notifications/operations";
        var url = endpoint + $"?projectId={project.Id}&read=false&search=duong%20dang&limit=2";
        var first = await client.GetFromJsonAsync<NotificationPageDto>(url);
        Assert.NotNull(first);
        Assert.Equal(new[] { newest.Id, middle.Id }, first.Items.Select(row => row.Id));
        var cursor = Uri.EscapeDataString(first.NextCursor!);
        var second = await client.GetFromJsonAsync<NotificationPageDto>(url + "&cursor=" + cursor);
        Assert.NotNull(second);
        Assert.Equal(oldest.Id, Assert.Single(second.Items).Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url.Replace("read=false", "read=true", StringComparison.Ordinal) +
            "&cursor=" + cursor)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await otherClient.GetAsync(url + "&cursor=" + cursor)).StatusCode);

        var byBody = await client.GetFromJsonAsync<NotificationPageDto>(endpoint + "?search=doi%20be%20rong&limit=2");
        Assert.NotNull(byBody);
        Assert.Equal(oldest.Id, Assert.Single(byBody.Items).Id);
        var byCode = await client.GetFromJsonAsync<NotificationPageDto>(endpoint + "?read=true&search=" + project.ProjectCode.ToLowerInvariant());
        Assert.NotNull(byCode);
        Assert.Equal(read.Id, Assert.Single(byCode.Items).Id);
        var from = Uri.EscapeDataString(now.AddHours(-2.5).ToString("O"));
        var to = Uri.EscapeDataString(now.AddHours(-1.5).ToString("O"));
        var byTime = await client.GetFromJsonAsync<NotificationPageDto>(url + $"&from={from}&to={to}");
        Assert.NotNull(byTime);
        Assert.Equal(middle.Id, Assert.Single(byTime.Items).Id);
        Assert.Equal(3, first.UnreadCount);
        var ascending = await client.GetFromJsonAsync<NotificationPageDto>(url + "&sort=oldest");
        Assert.Equal(new[] { oldest.Id, middle.Id }, ascending!.Items.Select(i => i.Id));
        await using (var db = fixture.CreateDbContext())
        {
            db.Add(new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = secret.Id,
                UserId = owner.Id,
                RoleCode = UserRoleCode.ProjectManager,
                Status = ProjectMemberStatus.Active,
                ValidFrom = membership.ValidFrom
            });
            await db.SaveChangesAsync();
        }
        using var bearer = factory.CreateClient();
        await Login(bearer, owner.Email!);
        using var batch = new HttpRequestMessage(HttpMethod.Post, "/api/v1/notifications/read-batch")
        {
            Content = JsonContent.Create(new { through = first.AsOf, projectId = project.Id })
        };
        batch.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var response = await bearer.SendAsync(batch);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, (await bearer.GetFromJsonAsync<NotificationPageDto>(url))!.UnreadCount);
        Assert.Equal(1, (await bearer.GetFromJsonAsync<NotificationPageDto>(endpoint + $"?projectId={secret.Id}"))!.UnreadCount);

        await using (var db = fixture.CreateDbContext())
            await db.ProjectMembers.Where(row => row.Id == membership.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, ProjectMemberStatus.Ended));
        var revoked = await client.GetFromJsonAsync<NotificationPageDto>(url + "&cursor=" + cursor);
        Assert.NotNull(revoked);
        Assert.Empty(revoked.Items);
    }

    private static async Task Login(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
    }
}
