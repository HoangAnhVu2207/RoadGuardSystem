using System.Text.Json;
namespace RoadGuardSystem.BusinessObjects.Repairs;

public sealed record FieldPolicySetRule(Guid PolicyRevisionId, Guid RouteVersionId, Guid SegmentId,
    decimal FromMeters, decimal ToMeters, decimal OffsetFromMeters, decimal OffsetToMeters);

/// <summary>Explicit immutable set of existing policy revisions and application scopes.</summary>
public sealed class FieldPolicySetRevision
{
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid PublishedBy { get; private set; }
    public string Name { get; private set; } = "";
    public string RulesJson { get; private set; } = "";
    public DateTimeOffset PublishedAt { get; private set; }
    public DateTimeOffset EffectiveFrom { get; private set; }
    public DateTimeOffset EffectiveTo { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public Guid? RevokedBy { get; private set; }
    public string? RevocationReason { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    private FieldPolicySetRevision() { }
    public static FieldPolicySetRevision Publish(Guid id, Guid project, Guid actor, string name,
        IReadOnlyList<FieldPolicySetRule> rules, DateTimeOffset from, DateTimeOffset until, DateTimeOffset at)
    {
        RepairGuards.Id(id); RepairGuards.Id(project); RepairGuards.Id(actor);
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count is < 1 or > 100 || rules.Any(x => x is null || x.PolicyRevisionId == Guid.Empty ||
            x.RouteVersionId == Guid.Empty || x.SegmentId == Guid.Empty || x.FromMeters < 0 ||
            x.ToMeters <= x.FromMeters || x.OffsetToMeters <= x.OffsetFromMeters ||
            new[] { x.FromMeters, x.ToMeters, x.OffsetFromMeters, x.OffsetToMeters }
                .Any(v => decimal.Round(v, 3) != v || Math.Abs(v) > 999999999.999m)) ||
            rules.Distinct().Count() != rules.Count || until <= from || until <= at)
            throw new ArgumentException("Published policy application requires explicit bounded scopes and validity.");
        return new()
        {
            Id = id,
            ProjectId = project,
            PublishedBy = actor,
            Name = RepairGuards.Text(name),
            RulesJson = JsonSerializer.Serialize(rules),
            EffectiveFrom = RepairGuards.Time(from),
            EffectiveTo = RepairGuards.Time(until),
            PublishedAt = RepairGuards.Time(at)
        };
    }
    public void Revoke(Guid actor, string reason, DateTimeOffset at)
    {
        RepairGuards.Id(actor);
        if (RevokedAt is not null || at < PublishedAt) throw new InvalidOperationException("Revocation is immutable.");
        RevokedBy = actor; RevocationReason = RepairGuards.Text(reason); RevokedAt = RepairGuards.Time(at);
    }
    public IReadOnlyList<FieldPolicySetRule> Rules() => JsonSerializer.Deserialize<FieldPolicySetRule[]>(RulesJson)!;
}
