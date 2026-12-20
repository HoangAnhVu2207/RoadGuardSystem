namespace RoadGuardSystem.BusinessObjects.Repairs;

/// <summary>A point inherits a server-established parent window. Creating or syncing it cannot renew that window.</summary>
public sealed class FieldPointWindow
{
    public Guid ParentStartOriginId { get; }
    public DateTimeOffset OriginalStartAt { get; }
    public DateTimeOffset ParentExpiresAt { get; }
    public DateTimeOffset GrantStartsAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    private FieldPointWindow(Guid origin, DateTimeOffset start, DateTimeOffset parentEnd,
        DateTimeOffset grantStart, DateTimeOffset end)
    {
        ParentStartOriginId = origin; OriginalStartAt = start; ParentExpiresAt = parentEnd;
        GrantStartsAt = grantStart; ExpiresAt = end;
    }
    public static FieldPointWindow Inherit(Guid parentStartOriginId, DateTimeOffset originalStartAt,
        DateTimeOffset parentExpiresAt, DateTimeOffset grantStartsAt, DateTimeOffset grantExpiresAt)
    {
        RepairGuards.Id(parentStartOriginId);
        var start = RepairGuards.Time(originalStartAt);
        var parentEnd = RepairGuards.Time(parentExpiresAt);
        var grantStart = RepairGuards.Time(grantStartsAt);
        var grantEnd = RepairGuards.Time(grantExpiresAt);
        if (parentEnd <= start || parentEnd - start > TimeSpan.FromHours(24) || grantEnd <= grantStart)
            throw new ArgumentException("An established parent window and bounded grant are required.");
        var effectiveEnd = parentEnd < grantEnd ? parentEnd : grantEnd;
        var effectiveStart = start > grantStart ? start : grantStart;
        if (effectiveEnd <= effectiveStart) throw new ArgumentException("Parent and grant windows do not overlap.");
        return new(parentStartOriginId, start, parentEnd, grantStart, effectiveEnd);
    }

    public bool Allows(DateTimeOffset authoritativeEventAt)
    {
        var at = RepairGuards.Time(authoritativeEventAt);
        return at >= OriginalStartAt && at >= GrantStartsAt && at < ExpiresAt;
    }
}
