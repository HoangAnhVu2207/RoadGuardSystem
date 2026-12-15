namespace RoadGuardSystem.BusinessObjects.Repairs;

/// <summary>Calculates the exclusive deadline for issuing a Fast Track start under the pinned policy.</summary>
public static class FastTrackPolicyTime
{
    public static DateTimeOffset ExecutionDeadline(DateTimeOffset taskEndsAt, DateTimeOffset coverageEndsAt,
        DateTimeOffset? policyValidUntil = null)
    {
        var deadline = taskEndsAt <= coverageEndsAt ? taskEndsAt : coverageEndsAt;
        return policyValidUntil is { } policyEnd && policyEnd < deadline ? policyEnd : deadline;
    }
}
