using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.API.Controllers;
using RoadGuardSystem.Services.Messaging;
using Xunit;

namespace RoadGuardSystem.ApiTests.Notifications;

public sealed class NotificationActorValidationTests
{
    [Theory]
    [InlineData("INVALID", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("REPORTER", false)]
    public async Task InvalidActorOrRoleIsUnauthorizedBeforeService(string? role, bool validActor)
    {
        // Exercise the controller guard directly because bearer validation already rejects malformed roles.
        var service = DispatchProxy.Create<INotificationService, NotificationServiceSpy>();
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, validActor ? Guid.NewGuid().ToString() : "invalid-actor")
        };
        if (role is not null)
            claims.Add(new Claim("role", role));

        var controller = new NotificationsController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) }
            }
        };
        var id = Guid.NewGuid();
        var results = new[]
        {
            await Record.ExceptionAsync(async () => AssertUnauthorized(await controller.List(null, null, default))),
            await Record.ExceptionAsync(async () => AssertUnauthorized(await controller.Get(id, default))),
            await Record.ExceptionAsync(async () => AssertUnauthorized(await controller.MarkRead(id, "key", "\"version\"", default))),
            await Record.ExceptionAsync(async () => AssertUnauthorized(await controller.MarkRead(id, null, null, default)))
        };
        Assert.All(results, Assert.Null);
        Assert.Equal(0, ((NotificationServiceSpy)(object)service).Calls);
    }

    private static void AssertUnauthorized(IActionResult actual)
    {
        var result = Assert.IsType<ObjectResult>(actual);
        Assert.Equal(401, result.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Equal("auth_unauthorized", problem.Extensions["code"]);
    }

    public class NotificationServiceSpy : DispatchProxy
    {
        public int Calls { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Calls++;
            return targetMethod!.Name == nameof(INotificationService.ListAsync)
                ? Task.FromResult(new NotificationPageServiceResult(NotificationServiceStatus.Success))
                : Task.FromResult(new NotificationReadServiceResult(NotificationServiceStatus.NotFound));
        }
    }
}
