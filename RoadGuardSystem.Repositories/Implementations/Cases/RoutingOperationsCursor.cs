using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.Repositories.Cases;

namespace RoadGuardSystem.Repositories.Implementations.Cases;

// Each reader supplies its own purpose and normalized query. Tokens never grant access to the rows.
public static class RoutingOperationsCursor
{
    public sealed record Position(Guid Id, DateTimeOffset? At = null, bool Priority = false);
    private sealed record Cursor(Guid Actor, string Purpose, string QueryHash, Position Position);

    public static string Encode(IRoutingCursorCodec codec, Guid actor, string purpose, object query, Position position)
        => codec.Protect(JsonSerializer.Serialize(new Cursor(actor, purpose, Hash(query), position)));

    public static bool TryDecode(IRoutingCursorCodec codec, string? text, Guid actor, string purpose, object query,
        out Position? position)
    {
        position = null;
        if (text is null) return true;
        try
        {
            var value = JsonSerializer.Deserialize<Cursor>(codec.Unprotect(text));
            if (value is not { Position.Id: var id } || id == Guid.Empty || value.Actor != actor ||
                value.Purpose != purpose || value.QueryHash != Hash(query)) return false;
            position = value.Position;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException)
        {
            return false;
        }
    }

    private static string Hash(object query) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(query)));
}