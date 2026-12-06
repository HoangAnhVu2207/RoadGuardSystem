using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class FieldDiscoveryAdmissionTests
{
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid ParentTask = Guid.NewGuid();
    private static readonly Guid Assignment = Guid.NewGuid();
    private static readonly Guid Crew = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly Guid Road = Guid.NewGuid();
    private static readonly Guid PolicyId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public void VerifiedObservationWithinGrantCanOpenRepair()
        => Assert.Empty(FieldDiscoveryAdmission.Missing(Grant(), Facts(), Policy(), Now));

    [Theory]
    [InlineData("assignment", "FIELD_GRANT_SCOPE_MISMATCH")]
    [InlineData("crew", "FIELD_GRANT_SCOPE_MISMATCH")]
    [InlineData("project", "FIELD_GRANT_SCOPE_MISMATCH")]
    [InlineData("parent", "FIELD_GRANT_SCOPE_MISMATCH")]
    [InlineData("type", "FIELD_GRANT_SCOPE_MISMATCH")]
    [InlineData("frame", "FIELD_GRANT_SCOPE_MISMATCH")]
    [InlineData("bound", "FIELD_GRANT_SCOPE_MISMATCH")]
    [InlineData("coverage", "FIELD_COVERAGE_UNVERIFIED")]
    [InlineData("actor", "FIELD_CURRENT_AUTHORITY_REQUIRED")]
    [InlineData("location", "FIELD_LOCATION_UNVERIFIED")]
    [InlineData("conflict", "FIELD_SCOPE_CONFLICT")]
    [InlineData("photo", "FIELD_BEFORE_EVIDENCE_REQUIRED")]
    [InlineData("stop", "POLICY_STOPCONDITION")]
    [InlineData("stop-unknown", "STOP_CONDITION_OBSERVATION_UNKNOWN")]
    [InlineData("unit", "POLICY_WRONGUNIT")]
    [InlineData("threshold", "POLICY_THRESHOLDNOTMET")]
    [InlineData("value", "POLICY_UNKNOWNMEASUREMENT")]
    public void UnmetPracticalConditionRoutesObservationToManager(string change, string expected)
    {
        var facts = Facts();
        facts = change switch
        {
            "assignment" => facts with { ParentAssignmentId = Guid.NewGuid() },
            "crew" => facts with { CrewId = Guid.NewGuid() },
            "parent" => facts with { ParentTaskId = Guid.NewGuid() },
            "project" => facts with { ProjectId = Guid.NewGuid() },
            "type" => facts with { DefectTypeCode = "OTHER" },
            "frame" => facts with { Scope = Scope("other-version", 100, 101) },
            "bound" => facts with { Scope = Scope("pinned", 99, 101) },
            "coverage" => facts with { CoveragePermitsExecution = false },
            "actor" => facts with { CurrentAuthority = false },
            "location" => facts with { LocationVerified = false },
            "conflict" => facts with { ConflictingScope = true },
            "photo" => facts with { VerifiedBeforeEvidence = false },
            "stop" => facts with { StopObservations = new Dictionary<string, bool?> { ["TRAFFIC"] = true } },
            "stop-unknown" => facts with { StopObservations = new Dictionary<string, bool?> { ["TRAFFIC"] = null } },
            "unit" => facts with { Measurements = [new("Depth", 2, "cm")] },
            "threshold" => facts with { Measurements = [new("Depth", 8, "mm")] },
            "value" => facts with { Measurements = [new("Depth", null, "mm")] },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        Assert.Contains(expected, FieldDiscoveryAdmission.Missing(Grant(), facts, Policy(), Now));
    }

    [Fact]
    public void GrantExpiresAtExclusiveEndAndRevocationAppliesAtOnce()
    {
        var grant = Grant();
        Assert.Empty(FieldDiscoveryAdmission.Missing(grant, Facts(), Policy(), grant.EndsAt.AddTicks(-1)));
        Assert.Contains("FIELD_GRANT_NOT_ACTIVE", FieldDiscoveryAdmission.Missing(grant, Facts(), Policy(), grant.EndsAt));
        Assert.Contains("FIELD_GRANT_NOT_ACTIVE", FieldDiscoveryAdmission.Missing(grant with { IsRevoked = true }, Facts(), Policy(), Now));
    }

    [Fact]
    public void RevokedOrDifferentPolicyCannotBackTheGrant()
    {
        var policy = Policy();
        policy.Revoke(Guid.NewGuid(), Manager, UserRoleCode.ProjectManager, "Unsafe parameters", Now);
        Assert.Contains("POLICY_UNAVAILABLE", FieldDiscoveryAdmission.Missing(Grant(), Facts(), policy, Now));
        Assert.Contains("POLICY_UNAVAILABLE", FieldDiscoveryAdmission.Missing(Grant() with { PolicyRevisionId = Guid.NewGuid() }, Facts(), Policy(), Now));
    }

    private static FieldDiscoveryGrantTerms Grant()
        => new(Project, ParentTask, Assignment, Crew, PolicyId, "PATCH", "checklist-1", Scope("pinned", 100, 150),
            Now.AddHours(-1), Now.AddHours(1), false);

    private static FieldDiscoveryAdmissionFacts Facts()
        => new(Project, ParentTask, Assignment, Crew, "PATCH", Scope("pinned", 100, 101), true, true, true, true, false,
            [new("Depth", 2, "mm")], new Dictionary<string, bool?> { ["TRAFFIC"] = false });

    private static RepairActualScope Scope(string frame, decimal from, decimal to)
        => RepairActualScope.Create(Guid.NewGuid(), Road, frame, "KD", from, to, -2, 2);

    private static RepairPolicyRevision Policy()
        => RepairPolicyRevision.Publish(PolicyId, Project, 1, Manager, UserRoleCode.ProjectManager,
            Now.AddDays(-1), "PATCH", "checklist-1", [new("Depth", "mm", 0, 5)], ["TRAFFIC"]);
}
