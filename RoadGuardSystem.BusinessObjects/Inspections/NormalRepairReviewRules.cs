namespace RoadGuardSystem.BusinessObjects.Inspections;

public static class NormalRepairReviewRules
{
    public static (DateTimeOffset? DueAt, string? ErrorCode) ResolveDeadline(
        DateTimeOffset current, DateTimeOffset? proposed, DateTimeOffset? requested, DateTimeOffset now, bool opensRound)
    {
        if (requested <= now)
            return (null, "round_deadline_required");

        if (proposed > now && requested.HasValue && proposed != requested)
            return (null, "round_deadline_conflict");

        var next = requested ?? (proposed > now ? proposed : null);
        if (!opensRound)
            return (next, null);

        next ??= current > now ? current : null;
        return next.HasValue ? (next, null) : (null, "round_deadline_required");
    }
}
