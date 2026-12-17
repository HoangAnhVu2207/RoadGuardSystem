namespace RoadGuardSystem.aBusinessObjects.Commons;

/// <summary>Calendar date for project membership and warranty in Vietnam (UTC+07:00).</summary>
public static class VietnamBusinessDate
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(7);

    public static DateOnly From(DateTimeOffset instant) =>
        DateOnly.FromDateTime(instant.ToOffset(Offset).Date);
}
