using RoadGuardSystem.API.Constants;

namespace RoadGuardSystem.API.Authentication;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
internal sealed class AuthenticationChallengeCodeAttribute(string code) : Attribute
{
    public string Code { get; } = code;

    internal static string Resolve(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<AuthenticationChallengeCodeAttribute>()?.Code ?? ApiErrorCodes.Unauthorized;
}
