using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.Services.Authentication;
using RoadGuardSystem.Services.Options;
using RoadGuardSystem.aBusinessObjects.Commons;
using Xunit;

namespace RoadGuardSystem.ApiTests.Authentication;

[Trait("TaskId", "V2-P1-006..010")]
[Collection(AuthenticationApiFixture.Name)]
public sealed partial class V2IdentityOnboardingFlowTests
{
    private readonly AuthenticationSqlServerFixture _sql;

    public V2IdentityOnboardingFlowTests(AuthenticationSqlServerFixture sql)
    {
        _sql = sql;
    }

    [Fact]
    public async Task ReporterRegistration_VerifiesOneTimeOtpAndIssuesToken()
    {
        var sender = new CapturingIdentityMessageSender();
        await using var factory = Factory(sender);
        using var client = factory.CreateClient();
        var email = $"reporter.{Guid.NewGuid():N}@gmail.com";
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));

        var registration = await client.PostAsJsonAsync("/api/v1/auth/reporter-registrations", new
        {
            email,
            password = "Reporter1!",
            displayName = "Road Reporter",
            reporterType = "CITIZEN"
        });
        var intent = await registration.Content.ReadFromJsonAsync<JsonElement>();

        registration.StatusCode.Should().Be(HttpStatusCode.Accepted);
        registration.Headers.Location.Should().NotBeNull();
        sender.Otp.Should().NotBeNullOrWhiteSpace();
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var verified = await client.PostAsJsonAsync("/api/v1/auth/reporter-registrations/verify", new
        {
            intentId = intent.GetProperty("intentId").GetGuid(),
            otp = sender.Otp
        });

        verified.StatusCode.Should().Be(HttpStatusCode.OK);
        var tokens = await verified.Content.ReadFromJsonAsync<JsonElement>();
        tokens.GetProperty("user").GetProperty("role").GetString().Should().Be("REPORTER");
        await using var verification = _sql.CreateDbContext();
        var normalizedEmail = email.ToUpperInvariant();
        var user = await verification.Users.AsNoTracking().SingleAsync(item => item.NormalizedEmail == normalizedEmail);
        user.Status.Should().Be(UserStatus.Active);
        user.EmailConfirmed.Should().BeTrue();
        (await verification.ReporterRegistrationIntents.AsNoTracking()
            .SingleAsync(item => item.Id == intent.GetProperty("intentId").GetGuid())).OtpHash
            .Should().NotBe(sender.Otp);
    }

    [Fact]
    public async Task Invitation_SupervisorCreatesAndRecipientAcceptsOnce()
    {
        var supervisorName = $"invite_supervisor_{Guid.NewGuid():N}";
        await _sql.CreateUserAsync(supervisorName, "Supervisor1!", UserRoleCode.Supervisor);
        var sender = new CapturingIdentityMessageSender();
        await using var factory = Factory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, supervisorName, "Supervisor1!");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var email = $"invitee.{Guid.NewGuid():N}@example.test";

        var created = await client.PostAsJsonAsync("/api/v1/invitations", new
        {
            email,
            role = "OPERATOR",
            projectIds = Array.Empty<Guid>()
        });

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        created.Headers.Location.Should().NotBeNull();
        created.Headers.ETag.Should().NotBeNull();
        sender.InvitationToken.Should().NotBeNullOrWhiteSpace();
        var firstToken = sender.InvitationToken;
        var projectId = Guid.NewGuid();
        await using (var projectDb = _sql.CreateDbContext())
        {
            projectDb.Projects.Add(RoadGuardSystem.BusinessObjects.Projects.Project.Create(
                projectId, $"INV-{Guid.NewGuid():N}", "Invitation preview project", null, null, null, null, DateTimeOffset.UtcNow));
            await projectDb.SaveChangesAsync();
        }
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var withProject = await client.PostAsJsonAsync("/api/v1/invitations", new
        {
            email = $"preview.{Guid.NewGuid():N}@example.test",
            role = "CREW",
            projectIds = new[] { projectId }
        });
        withProject.StatusCode.Should().Be(HttpStatusCode.Created);
        sender.InvitationToken.Should().NotBeNullOrWhiteSpace();
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        var preview = await client.PostAsJsonAsync("/api/v1/invitations/preview", new { invitationToken = sender.InvitationToken });
        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        preview.Headers.CacheControl!.NoStore.Should().BeTrue();
        var previewBody = await preview.Content.ReadFromJsonAsync<JsonElement>();
        previewBody.GetProperty("role").GetString().Should().Be("CREW");
        previewBody.GetProperty("projects")[0].GetProperty("id").GetGuid().Should().Be(projectId);
        previewBody.GetProperty("projects")[0].GetProperty("name").GetString().Should().Be("Invitation preview project");
        previewBody.GetProperty("expiresAt").GetDateTimeOffset().Should().BeAfter(DateTimeOffset.UtcNow);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var acceptedPreviewed = await client.PostAsJsonAsync("/api/v1/invitations/accept", new
        {
            invitationToken = sender.InvitationToken,
            displayName = "Previewed Crew",
            password = "Crew1!"
        });
        acceptedPreviewed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await acceptedPreviewed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("user").GetProperty("role").GetString().Should().Be("CREW");
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        var invalidPreview = await client.PostAsJsonAsync("/api/v1/invitations/preview", new { invitationToken = "invalid-token" });
        invalidPreview.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var missingPreview = await client.PostAsJsonAsync("/api/v1/invitations/preview", new { });
        missingPreview.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var accepted = await client.PostAsJsonAsync("/api/v1/invitations/accept", new
        {
            invitationToken = firstToken,
            displayName = "Invited Operator",
            password = "Operator1!"
        });

        accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("user").GetProperty("role").GetString().Should().Be("OPERATOR");
        (await client.PostAsJsonAsync("/api/v1/invitations/accept", new
        {
            invitationToken = firstToken,
            displayName = "Invited Operator",
            password = "Operator1!"
        })).StatusCode.Should().Be(HttpStatusCode.OK);
        var usedPreview = await client.PostAsJsonAsync("/api/v1/invitations/preview", new { invitationToken = firstToken });
        usedPreview.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task InvitationPreviewExpiredAndRevokedTokensReturnSameNotFound()
    {
        var supervisorName = $"preview_states_supervisor_{Guid.NewGuid():N}";
        await _sql.CreateUserAsync(supervisorName, "Supervisor1!", UserRoleCode.Supervisor);
        var sender = new CapturingIdentityMessageSender();
        await using var factory = Factory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, supervisorName, "Supervisor1!");

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var expiredEmail = $"expired.{Guid.NewGuid():N}@example.test";
        var expired = await client.PostAsJsonAsync("/api/v1/invitations", new
        {
            email = expiredEmail,
            role = "OPERATOR",
            projectIds = Array.Empty<Guid>()
        });
        expired.StatusCode.Should().Be(HttpStatusCode.Created);
        var expiredToken = sender.InvitationToken!;
        await using (var db = _sql.CreateDbContext())
        {
            var invitation = await db.StaffInvitations.SingleAsync(item => item.Email == expiredEmail);
            invitation.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        var expiredPreview = await client.PostAsJsonAsync("/api/v1/invitations/preview", new { invitationToken = expiredToken });
        expiredPreview.StatusCode.Should().Be(HttpStatusCode.NotFound);

        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var revokedEmail = $"revoked.{Guid.NewGuid():N}@example.test";
        var revoked = await client.PostAsJsonAsync("/api/v1/invitations", new
        {
            email = revokedEmail,
            role = "CREW",
            projectIds = Array.Empty<Guid>()
        });
        revoked.StatusCode.Should().Be(HttpStatusCode.Created);
        var revokedToken = sender.InvitationToken!;
        await using (var db = _sql.CreateDbContext())
        {
            var invitation = await db.StaffInvitations.SingleAsync(item => item.Email == revokedEmail);
            invitation.RevokedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        var revokedPreview = await client.PostAsJsonAsync("/api/v1/invitations/preview", new { invitationToken = revokedToken });
        revokedPreview.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }


    [Fact]
    public async Task ReporterRegistration_ResendInvalidatesOldOtp_UsingFakeSender()
    {
        var sender = new CapturingIdentityMessageSender();
        await using var factory = Factory(sender, zeroResendCooldown: true);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var registration = await client.PostAsJsonAsync("/api/v1/auth/reporter-registrations", new
        {
            email = $"resend.{Guid.NewGuid():N}@example.test",
            password = "Reporter1!",
            displayName = "Resend Reporter",
            reporterType = "CITIZEN"
        });
        var intentId = (await registration.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("intentId")
            .GetGuid();
        var oldOtp = sender.Otps.Single();
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));

        var resent = await client.PostAsJsonAsync("/api/v1/auth/reporter-registrations/resend", new { intentId });

        resent.StatusCode.Should().Be(HttpStatusCode.Accepted);
        sender.Otps.Should().HaveCount(2);
        var newOtp = sender.Otps[1];
        newOtp.Should().NotBe(oldOtp);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var oldCodeResult = await client.PostAsJsonAsync(
            "/api/v1/auth/reporter-registrations/verify",
            new { intentId, otp = oldOtp });
        oldCodeResult.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var newCodeResult = await client.PostAsJsonAsync(
            "/api/v1/auth/reporter-registrations/verify",
            new { intentId, otp = newOtp });
        newCodeResult.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ReporterVerification_WrongOtpConcurrentAttempts_PersistEachAttemptWithoutConsumption()
    {
        var sender = new CapturingIdentityMessageSender();
        await using var factory = Factory(sender);
        using var client = factory.CreateClient();
        var email = $"wrong-otp-race.{Guid.NewGuid():N}@example.test";
        var intentKey = Guid.NewGuid().ToString("N");
        client.DefaultRequestHeaders.Add("Idempotency-Key", intentKey);
        var registration = await client.PostAsJsonAsync("/api/v1/auth/reporter-registrations", new
        {
            email,
            password = "Reporter1!",
            displayName = "Wrong OTP Race",
            reporterType = "CITIZEN"
        });
        registration.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var intentId = (await registration.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("intentId").GetGuid();

        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        var requests = Enumerable.Range(0, 2).Select(async _ =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/reporter-registrations/verify")
            {
                Content = JsonContent.Create(new { intentId, otp = "000000" })
            };
            request.Headers.Add("Idempotency-Key", $"wrong-otp-race-{Guid.NewGuid():N}");
            return await client.SendAsync(request);
        }).ToArray();
        var responses = await Task.WhenAll(requests);

        responses.Should().OnlyContain(response => response.StatusCode == HttpStatusCode.BadRequest);
        await using var verification = _sql.CreateDbContext();
        var intent = await verification.ReporterRegistrationIntents.AsNoTracking().SingleAsync(item => item.Id == intentId);
        intent.FailedAttempts.Should().Be(2);
        intent.ConsumedAt.Should().BeNull();
        intent.EmailConfirmedAt.Should().BeNull();
    }

    private AuthenticationWebApplicationFactory Factory(
        CapturingIdentityMessageSender sender,
        bool zeroResendCooldown = false) =>
        new(_sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<IIdentityMessageSender>();
            services.AddSingleton<IIdentityMessageSender>(sender);
            if (zeroResendCooldown)
            {
                services.PostConfigure<IdentityOnboardingOptions>(options =>
                    options.OtpResendCooldownSeconds = 0);
            }
        });

    private static async Task AuthenticateAsync(HttpClient client, string username, string password)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = AuthenticationSqlServerFixture.EmailFor(username),
            password
        });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            body.GetProperty("accessToken").GetString());
    }

    private sealed class CapturingIdentityMessageSender : IIdentityMessageSender
    {
        public string? Otp { get; private set; }

        public List<string> Otps { get; } = [];

        public string? InvitationToken { get; private set; }

        public Task<bool> SendReporterOtpAsync(
            string email,
            string otp,
            CancellationToken cancellationToken = default)
        {
            Otp = otp;
            Otps.Add(otp);
            return Task.FromResult(true);
        }

        public Task<bool> SendInvitationAsync(
            string email,
            string displayName,
            string roleName,
            string invitationToken,
            DateTimeOffset expiresAt,
            CancellationToken cancellationToken = default)
        {
            InvitationToken = invitationToken;
            return Task.FromResult(true);
        }
    }
}
