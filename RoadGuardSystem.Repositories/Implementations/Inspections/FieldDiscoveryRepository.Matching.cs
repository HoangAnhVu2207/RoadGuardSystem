using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository : IFieldCandidateSourceReader
{
    public async Task<FieldCandidateSourceRead> ReadForMatchingInTransactionAsync(Guid actor, Guid project, Guid observation, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Matching requires the caller transaction.");
        if (!await HasAuthorityAsync(db, actor, UserRoleCode.ProjectManager, project, clock.GetUtcNow(), token))
            return new(403, "access_forbidden");
        var source = await FindAsync(project, observation, true, token);
        if (source is null || source.State == "DRAFT") return new(404, "not_found");
        if (source.LatestSubmissionId is null) return new(409, "source_not_ready");
        var submission = await Entries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == source.LatestSubmissionId &&
            x.ObservationId == observation && x.ProjectId == project && x.Kind == "SUBMISSION", token);
        if (submission is null) return new(409, "source_not_ready");
        var input = JsonSerializer.Deserialize<FieldDiscoverySubmitInput>(submission.PayloadJson, Json)!;
        var parent = await ParentAsync(db, project, source.ParentTaskId, token);
        if (parent?.SegmentSetId is not Guid set || input.Scope is { } scope &&
            (scope.RouteVersionId != parent.RoadSectionVersionId || scope.SegmentSetId != set))
            return new(409, "source_not_ready");
        var frame = await (from route in db.RoadSectionVersions.AsNoTracking()
                           join road in db.RoadSections.AsNoTracking() on route.RoadSectionId equals road.Id
                           join segmentSet in db.RoadSegmentSets.AsNoTracking() on route.Id equals segmentSet.RoadSectionVersionId
                           where road.ProjectId == project && route.Id == parent.RoadSectionVersionId && segmentSet.Id == set
                           select new
                           {
                               RouteId = route.Id,
                               route.VersionNo,
                               route.IsCurrent,
                               route.CrsProfileRevisionId,
                               SetId = segmentSet.Id,
                               SetVersion = EF.Property<byte[]>(segmentSet, "RowVersion")
                           }).SingleOrDefaultAsync(token);
        if (frame is null) return new(409, "source_not_ready");
        var frameVersion = RoadGuardSystem.Repositories.Implementations.Repairs.RoadCoverageResolver.Hash(frame);
        var observedSegment = input.LocationProof is { Kind: "POSITION_CHECKLIST", Checklist: "SEGMENT_MARKINGS_CONFIRMED" }
            ? input.LocationProof.ObservedSegmentId : null;
        if (observedSegment is Guid segment && !await db.RoadSegments.AnyAsync(x => x.Id == segment && x.SegmentSetId == set, token))
            return new(409, "source_not_ready");
        var evidence = await db.Set<RoadGuardSystem.BusinessObjects.Inspections.FieldDiscoveryEvidence>().AsNoTracking()
            .Where(x => x.EntryId == submission.Id).Select(x => x.FileId).OrderBy(x => x).ToArrayAsync(token);
        // These remain Crew declarations, not a PM-confirmed metric target or a certified physical position.
        var locationStatus = input.LocationProof?.Kind == "POSITION_CHECKLIST" && observedSegment.HasValue
            ? "FIELD_SEGMENT_DECLARED_REQUIRES_REVIEW" : "FIELD_POSITION_UNCONFIRMED";
        return new(200, Facts: new(observation, Version(source.RowVersion), parent.RoadSectionVersionId, set, frameVersion,
            observedSegment, input.DefectTypeCode, input.ObservedAt, source.DefectId, locationStatus, evidence));
    }
}
