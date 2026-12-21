namespace RoadGuardSystem.BusinessObjects.Repairs;

public sealed record FieldDiscoveryGrantTerms(Guid ProjectId, Guid ParentTaskId, Guid ParentAssignmentId,
    Guid CrewId, Guid PolicyRevisionId, string DefectTypeCode, string ChecklistVersion, RepairActualScope Scope,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool IsRevoked);

public sealed record FieldDiscoveryAdmissionFacts(Guid ProjectId, Guid ParentTaskId, Guid ParentAssignmentId,
    Guid CrewId, string DefectTypeCode, RepairActualScope? Scope, bool CurrentAuthority, bool CoveragePermitsExecution,
    bool LocationVerified, bool VerifiedBeforeEvidence, bool ConflictingScope, IReadOnlyList<RepairMeasurementFact> Measurements,
    IReadOnlyDictionary<string, bool?> StopObservations);

public static class FieldDiscoveryAdmission
{
    public static string[] Missing(FieldDiscoveryGrantTerms? grant, FieldDiscoveryAdmissionFacts facts,
        RepairPolicyRevision? policy, DateTimeOffset now)
    {
        var missing = new List<string>();
        if (!facts.CurrentAuthority) missing.Add("FIELD_CURRENT_AUTHORITY_REQUIRED");
        if (!facts.CoveragePermitsExecution) missing.Add("FIELD_COVERAGE_UNVERIFIED");
        if (!facts.LocationVerified || facts.Scope is null) missing.Add("FIELD_LOCATION_UNVERIFIED");
        if (!facts.VerifiedBeforeEvidence) missing.Add("FIELD_BEFORE_EVIDENCE_REQUIRED");
        if (facts.ConflictingScope) missing.Add("FIELD_SCOPE_CONFLICT");

        if (grant is null)
        {
            missing.Add("FIELD_GRANT_REQUIRED");
            return [.. missing];
        }

        if (grant.IsRevoked || now < grant.StartsAt || now >= grant.EndsAt)
            missing.Add("FIELD_GRANT_NOT_ACTIVE");
        if (grant.ProjectId != facts.ProjectId || grant.ParentTaskId != facts.ParentTaskId ||
            grant.ParentAssignmentId != facts.ParentAssignmentId || grant.CrewId != facts.CrewId ||
            grant.DefectTypeCode != facts.DefectTypeCode || facts.Scope is { } scope && !Contains(grant.Scope, scope))
            missing.Add("FIELD_GRANT_SCOPE_MISMATCH");

        if (policy is null || policy.IsRevoked || policy.Id != grant.PolicyRevisionId ||
            policy.ProjectId != grant.ProjectId || policy.DefectTypeCode != grant.DefectTypeCode ||
            policy.ChecklistVersion != grant.ChecklistVersion)
        {
            missing.Add("POLICY_UNAVAILABLE");
            return [.. missing];
        }

        if (policy.StopConditions.Any(code => !facts.StopObservations.TryGetValue(code, out var observed) || observed is null))
            missing.Add("STOP_CONDITION_OBSERVATION_UNKNOWN");
        var eligibility = policy.Evaluate(facts.Measurements,
            facts.StopObservations.Where(entry => entry.Value == true).Select(entry => entry.Key).ToArray());
        if (!eligibility.Eligible)
            missing.Add("POLICY_" + eligibility.Reason.ToString().ToUpperInvariant());
        return [.. missing];
    }

    public static bool Contains(RepairActualScope outer, RepairActualScope inner)
        => outer.PhysicalRoadId == inner.PhysicalRoadId && outer.LocationVersion == inner.LocationVersion &&
           outer.From <= inner.From && outer.To >= inner.To &&
           outer.OffsetFrom <= inner.OffsetFrom && outer.OffsetTo >= inner.OffsetTo;
}
