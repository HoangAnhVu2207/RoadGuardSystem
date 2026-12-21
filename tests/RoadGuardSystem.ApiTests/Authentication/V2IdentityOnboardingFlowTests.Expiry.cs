using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.Services.Authentication;
using RoadGuardSystem.aBusinessObjects.Commons;
using Xunit;
using Microsoft.OpenApi;

namespace RoadGuardSystem.ApiTests.Authentication;

public sealed partial class V2IdentityOnboardingFlowTests
{
    [Fact]
    public async Task ReporterOtpExpiryRecoveryAndGenerationReplayAreDurable()
    {
        var clock = new RegistrationClock();
        var sender = new CapturingIdentityMessageSender();
        await using var factory = ExpiryFactory(sender, clock, compressLifecycle: true);
        using var client = factory.CreateClient();
        var swagger = factory.Services.GetRequiredService<Swashbuckle.AspNetCore.Swagger.ISwaggerProvider>().GetSwagger("v1");
        Assert.Equal("date-time", swagger.Components.Schemas["RegistrationIntentResponseDto"].Properties["expiresAt"].Format);
        Assert.Equal("^[0-9]{6}$", swagger.Components.Schemas["VerifyReporterOtpRequestDto"].Properties["otp"].Pattern);
        foreach (var suffix in new[] { "/verify", "/resend" })
            Assert.Contains("registration_otp_expired", swagger.Paths["/api/v1/auth/reporter-registrations" + suffix].Operations[Microsoft.OpenApi.Models.OperationType.Post].Responses["410"].Description);
        if (Environment.GetEnvironmentVariable("RG_OTP_SWAGGER") is { } output)
        {
            using var document = new StringWriter(); var writer = new Microsoft.OpenApi.Writers.OpenApiJsonWriter(document);
            swagger.SerializeAsV3(writer); await File.WriteAllTextAsync(output, document.ToString());
        }
        var email = $"expiry-{Guid.NewGuid():N}@example.test";
        var key = Guid.NewGuid().ToString();
        var payload = RegistrationPayload(email);
        var initial = await Command(client, "", payload, key, HttpStatusCode.Accepted);
        var id = initial.GetProperty("intentId").GetGuid();
        var expiry = initial.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.Equal(clock.Now.AddMinutes(10), expiry);
        Assert.Equal(TimeSpan.Zero, expiry.Offset);
        Assert.Equal(60, initial.GetProperty("resendAfterSeconds").GetInt32());
        Assert.Equal(expiry, (await Command(client, "", payload, key, HttpStatusCode.Accepted)).GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Single(sender.Otps);
        await Error(client, "", RegistrationPayload(email, "Different"), "duplicate_request", HttpStatusCode.Conflict, key);
        var originalOtp = sender.Otp!;
        await Error(client, "/verify", new { intentId = id, otp = originalOtp == "000000" ? "111111" : "000000" }, "registration_otp_invalid", HttpStatusCode.BadRequest);
        await Error(client, "/verify", new { intentId = id, otp = "bad" }, "validation_error", HttpStatusCode.BadRequest);
        await Error(client, "/verify", new { intentId = Guid.NewGuid(), otp = "123456" }, "not_found", HttpStatusCode.NotFound);
        await Error(client, "/resend", new { intentId = Guid.NewGuid() }, "not_found", HttpStatusCode.NotFound);
        await using var db = _sql.CreateDbContext();
        var first = await db.ReporterRegistrationIntents.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(expiry, first.ExpiresAt);
        Assert.Equal(1, first.FailedAttempts); // DTO validation did not count as a wrong OTP.
        var originalUser = await db.Users.AsNoTracking().SingleAsync(x => x.Id == first.UserId);

        // Separate intent proves the open interval immediately before expiry.
        var beforeEmail = $"before-{Guid.NewGuid():N}@example.test";
        var before = await Command(client, "", RegistrationPayload(beforeEmail), Guid.NewGuid().ToString(), HttpStatusCode.Accepted);
        var beforeOtp = sender.Otp!;
        clock.Now = expiry.AddTicks(-1);
        var verifyKey = Guid.NewGuid().ToString();
        var verifyPayload = new { intentId = before.GetProperty("intentId").GetGuid(), otp = beforeOtp };
        await Command(client, "/verify", verifyPayload, verifyKey, HttpStatusCode.OK);
        await Error(client, "/verify", new { verifyPayload.intentId, otp = beforeOtp == "000000" ? "111111" : "000000" }, "duplicate_request", HttpStatusCode.Conflict, verifyKey);
        clock.Now = expiry;
        await Error(client, "/verify", new { intentId = id, otp = originalOtp }, "registration_otp_expired", HttpStatusCode.Gone);
        await Error(client, "/resend", new { intentId = id }, "registration_otp_expired", HttpStatusCode.Gone);
        clock.Now = expiry.AddTicks(1);
        await Error(client, "/verify", new { intentId = id, otp = originalOtp }, "registration_otp_expired", HttpStatusCode.Gone);
        // Consumed precedes expired; committed verify replay still returns tokens.
        await Command(client, "/verify", verifyPayload, verifyKey, HttpStatusCode.OK);
        await Error(client, "/verify", verifyPayload, "registration_intent_consumed", HttpStatusCode.Conflict);
        await Error(client, "/resend", new { verifyPayload.intentId }, "registration_intent_consumed", HttpStatusCode.Conflict);

        var opaque = await Command(client, "", RegistrationPayload(email, password: "WrongPassword1!"), Guid.NewGuid().ToString(), HttpStatusCode.Accepted);
        var opaqueId = opaque.GetProperty("intentId").GetGuid();
        Assert.Null((await db.ReporterRegistrationIntents.AsNoTracking().SingleAsync(x => x.Id == opaqueId)).UserId);
        await Error(client, "/verify", new { intentId = opaqueId, otp = sender.Otp }, "registration_otp_invalid", HttpStatusCode.BadRequest);
        clock.Now = clock.Now.AddSeconds(60);
        var recoveryKey = Guid.NewGuid().ToString();
        var recoveryPayload = RegistrationPayload(email, "Ignored replacement profile", "INVESTOR_REPRESENTATIVE");
        var recovered = await Command(client, "", recoveryPayload, recoveryKey, HttpStatusCode.Accepted);
        var recoveredId = recovered.GetProperty("intentId").GetGuid();
        var recoveredOtp = sender.Otp!;
        var recoveredRow = await db.ReporterRegistrationIntents.AsNoTracking().SingleAsync(x => x.Id == recoveredId);
        Assert.Equal(originalUser.Id, recoveredRow.UserId);
        Assert.Equal(ReporterType.Citizen, recoveredRow.ReporterType);
        Assert.Equal(clock.Now.AddMinutes(10), recovered.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Null((await db.ReporterRegistrationIntents.AsNoTracking().SingleAsync(x => x.Id == id)).UserId);
        var mails = sender.Otps.Count;
        Assert.Equal(recoveredId, (await Command(client, "", recoveryPayload, recoveryKey, HttpStatusCode.Accepted)).GetProperty("intentId").GetGuid());
        Assert.Equal(mails, sender.Otps.Count);
        Assert.Equal(expiry, (await Command(client, "", payload, key, HttpStatusCode.Accepted)).GetProperty("expiresAt").GetDateTimeOffset());
        await Error(client, "/verify", new { intentId = id, otp = originalOtp }, "registration_otp_expired", HttpStatusCode.Gone);
        var activationKey = Guid.NewGuid().ToString();
        var activation = new { intentId = recoveredId, otp = recoveredOtp };
        await Command(client, "/verify", activation, activationKey, HttpStatusCode.OK);
        await Command(client, "/verify", activation, activationKey, HttpStatusCode.OK);
        var currentUser = await db.Users.AsNoTracking().SingleAsync(x => x.Id == originalUser.Id);
        Assert.Equal(originalUser.PasswordHash, currentUser.PasswordHash);
        Assert.Equal(originalUser.DisplayName, currentUser.DisplayName);
        Assert.Equal(UserStatus.Active, currentUser.Status);
        var normalizedEmail = email.ToUpperInvariant();
        Assert.Equal(1, await db.Users.CountAsync(x => x.NormalizedEmail == normalizedEmail));
        Assert.Equal(1, await db.Sessions.CountAsync(x => x.UserId == originalUser.Id));

        // Successful resend snapshots survive a later generation; replay sends no mail.
        var resendEmail = $"resend-{Guid.NewGuid():N}@example.test";
        var resendRegistrationKey = Guid.NewGuid().ToString();
        var registered = await Command(client, "", RegistrationPayload(resendEmail), resendRegistrationKey, HttpStatusCode.Accepted);
        var resendId = registered.GetProperty("intentId").GetGuid();
        var invalidatedOtp = sender.Otp!;
        clock.Now = clock.Now.AddSeconds(59);
        await Error(client, "/resend", new { intentId = resendId }, "validation_error", HttpStatusCode.TooManyRequests);
        clock.Now = clock.Now.AddSeconds(1);
        var resendKey = Guid.NewGuid().ToString();
        var resent = await Command(client, "/resend", new { intentId = resendId }, resendKey, HttpStatusCode.Accepted);
        Assert.Equal(clock.Now.AddMinutes(10), resent.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(registered.GetProperty("expiresAt").GetDateTimeOffset(),
            (await Command(client, "", RegistrationPayload(resendEmail), resendRegistrationKey, HttpStatusCode.Accepted)).GetProperty("expiresAt").GetDateTimeOffset());
        await Error(client, "/resend", new { intentId = id }, "duplicate_request", HttpStatusCode.Conflict, resendKey);
        await Error(client, "/verify", new { intentId = resendId, otp = invalidatedOtp }, "registration_otp_invalid", HttpStatusCode.BadRequest);
        clock.Now = clock.Now.AddSeconds(60);
        await Command(client, "/resend", new { intentId = resendId }, Guid.NewGuid().ToString(), HttpStatusCode.Accepted);
        mails = sender.Otps.Count;
        Assert.Equal(resent.GetProperty("expiresAt").GetDateTimeOffset(), (await Command(client, "/resend", new { intentId = resendId }, resendKey, HttpStatusCode.Accepted)).GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(mails, sender.Otps.Count);
        clock.Now = clock.Now.AddSeconds(60);
        await Command(client, "/resend", new { intentId = resendId }, Guid.NewGuid().ToString(), HttpStatusCode.Accepted);
        clock.Now = clock.Now.AddSeconds(60);
        await Error(client, "/resend", new { intentId = resendId }, "validation_error", HttpStatusCode.TooManyRequests);
        for (var attempt = 0; attempt < 5; attempt++)
            await Error(client, "/verify", new { intentId = resendId, otp = sender.Otp == "000000" ? "111111" : "000000" }, "registration_otp_invalid", HttpStatusCode.BadRequest);
        await Error(client, "/verify", new { intentId = resendId, otp = sender.Otp }, "registration_otp_attempts_exceeded", HttpStatusCode.TooManyRequests);
        Assert.Equal(5, (await db.ReporterRegistrationIntents.AsNoTracking().SingleAsync(x => x.Id == resendId)).FailedAttempts);
    }

    [Fact]
    public async Task ReporterOtpVerifyResendAndRecoveryRacesRemainSingleActivation()
    {
        var clock = new RegistrationClock(); var sender = new CapturingIdentityMessageSender();
        await using var factory = ExpiryFactory(sender, clock); using var client = factory.CreateClient();
        var email = $"otp-race-{Guid.NewGuid():N}@example.test";
        var registered = await Command(client, "", RegistrationPayload(email), Guid.NewGuid().ToString(), HttpStatusCode.Accepted);
        var id = registered.GetProperty("intentId").GetGuid(); var originalOtp = sender.Otp!;
        clock.Now = clock.Now.AddSeconds(60);
        var race = await Task.WhenAll(Send(client, "/verify", new { intentId = id, otp = originalOtp }, Guid.NewGuid().ToString()),
            Send(client, "/resend", new { intentId = id }, Guid.NewGuid().ToString()));
        Assert.Contains(race[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        Assert.Contains(race[1].StatusCode, new[] { HttpStatusCode.Accepted, HttpStatusCode.Conflict });
        if (race[1].StatusCode == HttpStatusCode.Accepted)
        {
            Assert.Equal(HttpStatusCode.BadRequest, race[0].StatusCode);
            await Command(client, "/verify", new { intentId = id, otp = sender.Otp }, Guid.NewGuid().ToString(), HttpStatusCode.OK);
        }
        else Assert.Equal(HttpStatusCode.OK, race[0].StatusCode);
        await using var db = _sql.CreateDbContext();
        var user = (await db.ReporterRegistrationIntents.AsNoTracking().SingleAsync(x => x.Id == id)).UserId!.Value;
        Assert.Equal(1, await db.Sessions.CountAsync(x => x.UserId == user));

        var recoveryEmail = $"recover-race-{Guid.NewGuid():N}@example.test";
        var pending = await Command(client, "", RegistrationPayload(recoveryEmail), Guid.NewGuid().ToString(), HttpStatusCode.Accepted);
        var oldId = pending.GetProperty("intentId").GetGuid();
        var recoveryUser = (await db.ReporterRegistrationIntents.AsNoTracking().SingleAsync(x => x.Id == oldId)).UserId!.Value;
        clock.Now = clock.Now.AddMinutes(10);
        var mails = sender.Otps.Count;
        var registers = await Task.WhenAll(Send(client, "", RegistrationPayload(recoveryEmail), Guid.NewGuid().ToString()),
            Send(client, "", RegistrationPayload(recoveryEmail), Guid.NewGuid().ToString()));
        Assert.Single(registers.Where(x => x.StatusCode == HttpStatusCode.Accepted));
        Assert.Single(registers.Where(x => x.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(mails + 1, sender.Otps.Count);
        Assert.Equal(1, await db.ReporterRegistrationIntents.CountAsync(x => x.UserId == recoveryUser && x.ConsumedAt == null));
        Assert.Null((await db.ReporterRegistrationIntents.AsNoTracking().SingleAsync(x => x.Id == oldId)).UserId);
        var winner = await registers.Single(x => x.StatusCode == HttpStatusCode.Accepted).Content.ReadFromJsonAsync<JsonElement>();
        await Command(client, "/verify", new { intentId = winner.GetProperty("intentId").GetGuid(), otp = sender.Otp }, Guid.NewGuid().ToString(), HttpStatusCode.OK);
        Assert.Equal(1, await db.Sessions.CountAsync(x => x.UserId == recoveryUser));
        var otherRole = await _sql.CreateUserAsync("nonreporter-" + Guid.NewGuid().ToString("N"), "Reporter1!", UserRoleCode.ProjectManager);
        var otherOpaque = await Command(client, "", RegistrationPayload(otherRole.Email!), Guid.NewGuid().ToString(), HttpStatusCode.Accepted);
        await Error(client, "/verify", new { intentId = otherOpaque.GetProperty("intentId").GetGuid(), otp = sender.Otp }, "registration_otp_invalid", HttpStatusCode.BadRequest);
        Assert.Equal(UserRoleCode.ProjectManager, (await db.Users.AsNoTracking().SingleAsync(x => x.Id == otherRole.Id)).RoleCode);
        Assert.False(await db.Sessions.AnyAsync(x => x.UserId == otherRole.Id));

        var active = await Command(client, "", RegistrationPayload(recoveryEmail), Guid.NewGuid().ToString(), HttpStatusCode.Accepted);
        await Error(client, "/verify", new { intentId = active.GetProperty("intentId").GetGuid(), otp = sender.Otp }, "registration_otp_invalid", HttpStatusCode.BadRequest);
        Assert.Equal(1, await db.Sessions.CountAsync(x => x.UserId == recoveryUser));
    }

    private AuthenticationWebApplicationFactory ExpiryFactory(
        CapturingIdentityMessageSender sender, RegistrationClock clock, bool compressLifecycle = false) =>
        new(_sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<IIdentityMessageSender>(); services.AddSingleton<IIdentityMessageSender>(sender);
            services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock);
            // This scenario advances many OTP lifecycles without advancing the HTTP admission clock.
            if (compressLifecycle)
                services.PostConfigure<AuthRateLimitOptions>(options => options.Enabled = false);
        });

    private static object RegistrationPayload(string email, string displayName = "Original Reporter", string reporterType = "CITIZEN", string password = "Reporter1!") =>
        new { email, password, displayName, reporterType };

    private static async Task<HttpResponseMessage> Send(HttpClient client, string suffix, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/reporter-registrations" + suffix) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> Command(HttpClient client, string suffix, object body, string key, HttpStatusCode status)
    {
        using var response = await Send(client, suffix, body, key);
        Assert.True(response.StatusCode == status, $"{suffix}: expected {status}, got {response.StatusCode}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).Clone();
    }

    private static async Task Error(HttpClient client, string suffix, object body, string code, HttpStatusCode status, string? key = null)
    {
        var problem = await Command(client, suffix, body, key ?? Guid.NewGuid().ToString(), status);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.True(problem.TryGetProperty("correlationId", out var correlation) && !string.IsNullOrWhiteSpace(correlation.GetString()));
    }

    private sealed class RegistrationClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
