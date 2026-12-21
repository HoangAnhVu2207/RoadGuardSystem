using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
namespace RoadGuardSystem.Repositories.Implementations.Inspections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPolicyAssignmentScope(Guid PhysicalRoadId, Guid RouteVersionId, Guid SegmentSetId,
    Guid SegmentId, decimal FromMeters, decimal ToMeters, decimal OffsetFromMeters, decimal OffsetToMeters);

internal static class FieldPolicyAssignmentAdmission
{
    internal const string FeatureKey = "Features:FieldPointPolicyAuthorityEnabled";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static FieldPolicyAssignmentScope? ParseScope(string json)
    {
        try
        {
            var x = JsonSerializer.Deserialize<FieldPolicyAssignmentScope>(json, Json);
            return x is not null && x.PhysicalRoadId != Guid.Empty && x.RouteVersionId != Guid.Empty &&
                x.SegmentSetId != Guid.Empty && x.SegmentId != Guid.Empty && x.FromMeters >= 0 &&
                x.ToMeters > x.FromMeters && x.OffsetToMeters > x.OffsetFromMeters &&
                new[] { x.FromMeters, x.ToMeters, x.OffsetFromMeters, x.OffsetToMeters }.All(v =>
                    decimal.Round(v, 3) == v && Math.Abs(v) <= 999999999.999m) ? x : null;
        }
        catch (JsonException) { return null; }
    }
    internal static async Task<string?> ValidateAsync(RoadGuardDbContext db, Guid project, string defectType,
        FieldTaskCreateInputFact input, DateTimeOffset now, bool featureEnabled, CancellationToken token)
    {
        if (input.MeasurementExecutionMode is null)
            return input.PolicySetRevisionId is null ? null : "measurement_mode_required";
        if (!FieldPolicyPointRules.ValidMode(input.MeasurementExecutionMode)) return "measurement_mode_invalid";
        if (input.MeasurementExecutionMode == FieldPolicyPointRules.MeasureOnly)
            return input.PolicySetRevisionId is null ? null : "measure_only_has_no_repair_policy";
        if (!featureEnabled) return "feature_disabled";
        if (input.PolicySetRevisionId is not Guid set || set == Guid.Empty) return "published_policy_set_required";
        var scope = ParseScope(input.MeasurementScope);
        if (scope is null || scope.RouteVersionId != input.RouteVersionId || scope.SegmentSetId != input.SegmentSetId ||
            input.SlabId is not null) return "policy_assignment_scope_required";
        var revision = await db.Set<FieldPolicySetRevision>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == set && x.ProjectId == project, token);
        if (revision is null || revision.RevokedAt is not null || revision.PublishedAt > now ||
            revision.EffectiveFrom > now || revision.EffectiveTo <= now) return "policy_set_not_active";
        var rules = revision.Rules().Where(x => x.RouteVersionId == input.RouteVersionId && x.SegmentId == scope.SegmentId &&
            x.FromMeters <= scope.FromMeters && x.ToMeters >= scope.ToMeters &&
            x.OffsetFromMeters <= scope.OffsetFromMeters && x.OffsetToMeters >= scope.OffsetToMeters).ToArray();
        var ids = rules.Select(x => x.PolicyRevisionId).Distinct().ToArray();
        var matches = await db.Set<RepairPolicyRevision>().AsNoTracking().Where(x => ids.Contains(x.Id) &&
            x.ProjectId == project && x.DefectTypeCode == defectType && x.PublishedAt <= now)
            .Include(x => x.Revocations).ToArrayAsync(token);
        var current = matches.Where(x => !x.IsRevoked).ToArray();
        if (current.Length == 0) return "applicable_policy_required";
        if (rules.Count(x => current.Any(p => p.Id == x.PolicyRevisionId)) != 1) return "policy_application_ambiguous";
        return null;
    }
}
