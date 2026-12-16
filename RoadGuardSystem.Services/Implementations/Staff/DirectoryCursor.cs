using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.Repositories.Cases;

namespace RoadGuardSystem.Services.Staff;

public static class DirectoryCursor
{
    public static string Encode<T>(IRoutingCursorCodec codec, T position, object scope) =>
        codec.Protect(JsonSerializer.Serialize(new Cursor<T>(Fingerprint(scope), position)));

    public static bool TryDecode<T>(IRoutingCursorCodec codec, string? token, object scope, out T? position) where T : class
    {
        position = null;
        if (token is null) return true;
        try
        {
            var payload = JsonSerializer.Deserialize<Cursor<T>>(codec.Unprotect(token));
            if (payload is null || payload.Position is null || payload.Scope != Fingerprint(scope)) return false;
            position = payload.Position;
            return true;
        }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException)
        {
            return false;
        }
    }

    private static string Fingerprint(object scope) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope)));

    private sealed record Cursor<T>(string Scope, T Position);
}
