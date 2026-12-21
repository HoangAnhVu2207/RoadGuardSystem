using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Repairs;

public sealed class FieldDiscoveryFastTrackSqlTests(IdentitySqlServerFixture sql) : IClassFixture<IdentitySqlServerFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeProvider Clock = TimeProvider.System;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CoveredObservationCreatesOneAssignedChildAndRechecksGrantAtStart(bool revokeBeforeStart)
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var prior = await ND01OriginalWindowFixture.Prepare(db, new(source.Pm, source.Crew,
            source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = prior.Keys;
        var receipts = new IdempotencyOperationService(db);
        var repairs = new RepairWorkflowRepository(db, receipts, Clock);
        var field = new FieldInspectionWorkflowRepository(db, receipts, Clock);
        var observations = new FieldDiscoveryRepository(db, receipts, repairs, Clock);
        var defect = await db.Defects.AsNoTracking().SingleAsync(row => row.Id == source.Defect);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(row => row.Id == source.Defect)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync());
        var parentCreated = await field.ExecuteAsync(new(source.Project, null, "create",
            new FieldTaskCreateInputFact(source.Defect, defectVersion, null, "REPORTER", source.Route,
                source.Set, null, null, "PRE_MEASUREMENT", 1, "{}", "Inspect the road segment", source.Crew,
                Clock.GetUtcNow().AddDays(1)), Key(), null, new(source.Pm, UserRoleCode.ProjectManager, source.Pm, "DIRECT", true)),
            Guard(db, source, source.Pm, UserRoleCode.ProjectManager), default);
        Assert.True(parentCreated.Status == 201, $"Parent create returned {parentCreated.Status}/{parentCreated.Code}.");
        var parentId = Assert.IsType<JsonElement>(parentCreated.Value).GetProperty("id").GetGuid();
        await StartFieldTaskAsync(db, field, source, parentId);

        // Finish the prior repair through the existing BE path. Its valid coverage remains on record.
        var priorStart = await repairs.StartExecutionAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project,
            prior.Package, prior.Item, prior.First.TaskId,
            new(Guid.NewGuid(), prior.First.Id, Clock.GetUtcNow(), prior.Operation.Repair!.Start!.AssessmentId),
            Key(), await ItemVersionAsync(db, prior.Item)), default);
        AssertStatus(priorStart, 201);
        var repairParentDraft = await observations.CreateDraftAsync(source.Crew, UserRoleCode.RepairCrew, source.Project,
            prior.First.TaskId, new(Guid.NewGuid()), Key(), default);
        AssertStatus(repairParentDraft, 201);
        var repairParentObservationId = Assert.IsType<JsonElement>(repairParentDraft.Value).GetProperty("id").GetGuid();
        var repairParentSubmission = await observations.SubmitAsync(source.Crew, UserRoleCode.RepairCrew, source.Project,
            repairParentObservationId, new(Guid.NewGuid(), null, "New road damage found during repair",
                defect.DefectTypeCode, DefectSeverity.Low, Clock.GetUtcNow(), null, null, null, null, null, null),
            Key(), repairParentDraft.Version!, default);
        AssertStatus(repairParentSubmission, 201);
        var pending = Assert.IsType<JsonElement>(repairParentSubmission.Value).Deserialize<FieldDiscoveryView>(Json)!;
        Assert.Equal("PENDING_PM", pending.State);
        Assert.Equal(prior.First.TaskId, pending.ParentTaskId);
        Assert.Contains("FIELD_GRANT_REQUIRED", pending.ReasonCodes);
        Assert.Null(pending.Repair);
        await CloseRepairAsync(db, field, repairs, source, prior.Package, prior.Item, prior.First,
            priorStart.Version!, new("POSITION_CHECKLIST", "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", null, null,
                ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1));

        var parentAssignment = await db.FieldInspectionAssignments.AsNoTracking()
            .SingleAsync(row => row.FieldInspectionTaskId == parentId && row.Status == FieldInspectionAssignmentStatus.Active);
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().SingleAsync(row => row.ProjectId == source.Project);
        var segment = await db.RoadSegments.AsNoTracking().SingleAsync(row => row.SegmentSetId == source.Set);
        var scope = new RepairActualScopeData(source.Road, source.Route, source.Set, null, null, 1.2m, 1.6m, 0.2m, 0.6m);
        var now = Clock.GetUtcNow();
        var grantResult = await observations.CreateGrantAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, parentId,
            new(parentAssignment.Id, policy.Id, segment.Id, scope, "Published repair procedure", now, now.AddHours(2)), Key(), default);
        AssertStatus(grantResult, 201);
        var grant = Assert.IsType<JsonElement>(grantResult.Value).Deserialize<FieldDiscoveryGrantView>(Json)!;
        var list = await observations.ListGrantsAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, parentId, default);
        AssertStatus(list, 200);
        var crewGrant = Assert.Single(Assert.IsType<FieldDiscoveryGrantView[]>(list.Value));
        Assert.Equal(grant.Id, crewGrant.Id);
        Assert.Equal(policy.ChecklistVersion, crewGrant.ChecklistVersion);
        Assert.Equal(new RepairMeasurementRule("DepressionDepth", "mm", 0, 3), Assert.Single(crewGrant.Measurements));
        Assert.Equal("DANGER", Assert.Single(crewGrant.StopConditions));
        var draftResult = await observations.CreateDraftAsync(source.Crew, UserRoleCode.RepairCrew, source.Project,
            parentId, new(Guid.NewGuid()), Key(), default);
        AssertStatus(draftResult, 201);
        var draftId = Assert.IsType<JsonElement>(draftResult.Value).GetProperty("id").GetGuid();
        var photo = await VerifiedPhotoAsync(db, source, draftId, FieldDiscovery.PhotoPurpose);
        var proof = new RepairFieldPositionData("POSITION_CHECKLIST", "SEGMENT_MARKINGS_CONFIRMED", null, null,
            ObservedSegmentId: segment.Id, ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1.4);
        var input = new FieldDiscoverySubmitInput(Guid.NewGuid(), grant.Id, "Small defect found on the same trip",
            defect.DefectTypeCode, DefectSeverity.Low, Clock.GetUtcNow(), proof, scope, [Depth()],
            new() { ["DANGER"] = false }, [new(photo.Id, photo.Checksum, null, null, photo.UploadedAt)], policy.ChecklistVersion);
        var submit = await observations.SubmitAsync(source.Crew, UserRoleCode.RepairCrew, source.Project,
            draftId, input, Key(), draftResult.Version!, default);
        AssertStatus(submit, 201);
        var admitted = Assert.IsType<JsonElement>(submit.Value).Deserialize<FieldDiscoveryView>(Json)!;
        Assert.True(admitted.State == "FAST_TRACK_READY", string.Join(", ", admitted.ReasonCodes));
        Assert.NotNull(admitted.DefectId);
        Assert.NotEqual(source.Defect, admitted.DefectId);
        var child = Assert.IsType<FieldDiscoveryRepairView>(admitted.Repair);
        var replay = await observations.SubmitAsync(source.Crew, UserRoleCode.RepairCrew, source.Project,
            draftId, input, Key(), draftResult.Version!, default);
        AssertStatus(replay, 201);
        Assert.True(replay.Replayed);
        Assert.Equal(child, Assert.IsType<JsonElement>(replay.Value).Deserialize<FieldDiscoveryView>(Json)!.Repair);
        var task = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(row => row.Id == child.TaskId);
        Assert.Equal(FieldDiscovery.SourceKind, task.SourceKind);
        Assert.Equal(draftId, task.FieldDiscoveryId);
        Assert.Equal(admitted.DefectId, task.DefectId);
        Assert.Equal(parentId, admitted.ParentTaskId);
        Assert.Equal(parentAssignment.Id, admitted.ParentAssignmentId);
        Assert.Equal(source.Crew, await db.FieldInspectionAssignments.Where(row => row.Id == child.AssignmentId)
            .Select(row => row.AssignedToUserId).SingleAsync());
        Assert.Equal(FieldInspectionTaskStatus.InProgress, await db.FieldInspectionTasks.Where(row => row.Id == parentId)
            .Select(row => row.Status).SingleAsync());

        var first = await StartFieldTaskAsync(db, field, source, child.TaskId);
        var assessed = await repairs.AssessAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, child.PackageId,
            child.ItemId, child.TaskId, new(Guid.NewGuid(), first.Id, [Depth()],
                [new(Guid.NewGuid(), photo.Id, "BEFORE", photo.Checksum, photo.MimeType, photo.UploadedAt, "Measured position")],
                proof, StopConditions: new() { ["DANGER"] = false }), Key(), await ItemVersionAsync(db, child.ItemId)), default);
        AssertStatus(assessed, 201);
        var assessment = Assert.IsType<RepairAssessmentFact>(assessed.Value);
        Assert.True(assessment.Readiness == "READY", string.Join(", ", assessment.MissingReasons));
        if (revokeBeforeStart)
        {
            var revoked = await observations.RevokeGrantAsync(source.Pm, UserRoleCode.ProjectManager, source.Project,
                parentId, grant.Id, new("Trip authorization withdrawn"), Key(), grant.Version, default);
            AssertStatus(revoked, 200);
        }
        var start = await repairs.StartExecutionAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, child.PackageId,
            child.ItemId, child.TaskId, new(Guid.NewGuid(), first.Id, Clock.GetUtcNow(), assessment.Id), Key(), assessed.Version!), default);
        if (revokeBeforeStart)
        {
            AssertStatus(start, 409);
            Assert.Equal("field_observation_grant_not_active", start.Code);
            Assert.False(await db.Set<RepairExecutionStart>().AnyAsync(row => row.ItemId == child.ItemId));
        }
        else
        {
            AssertStatus(start, 201);
            await CloseRepairAsync(db, field, repairs, source, child.PackageId, child.ItemId, first,
                start.Version!, new("POSITION_CHECKLIST", "SEGMENT_MARKINGS_CONFIRMED", null, null,
                    ObservedSegmentId: segment.Id, ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1.4));
        }
    }

    private static async Task<FieldTaskStartOrigin> StartFieldTaskAsync(RoadGuardDbContext db,
        FieldInspectionWorkflowRepository field, H4GenuineRepairSource.Source source, Guid taskId)
    {
        var crew = new FieldAdmissionContext(source.Crew, UserRoleCode.RepairCrew, source.Crew, "DIRECT", true);
        var guard = Guard(db, source, source.Crew, UserRoleCode.RepairCrew);
        var accepted = await field.ExecuteAsync(new(source.Project, taskId, "accept",
            new FieldTaskActionInputFact("Accept assigned field tasks"), Key(), await TaskVersionAsync(db, taskId), crew), guard, default);
        Assert.True(accepted.Status == 201, $"Accept returned {accepted.Status}/{accepted.Code}.");
        var started = await field.ExecuteAsync(new(source.Project, taskId, "start",
            new FieldStartInputFact(Guid.NewGuid(), Clock.GetUtcNow()), Key(), await TaskVersionAsync(db, taskId), crew), guard, default);
        Assert.True(started.Status == 201, $"Field start returned {started.Status}/{started.Code}.");
        return await db.Set<FieldTaskStartOrigin>().AsNoTracking().SingleAsync(row => row.TaskId == taskId);
    }

    private static async Task CloseRepairAsync(RoadGuardDbContext db, FieldInspectionWorkflowRepository field,
        RepairWorkflowRepository repairs, H4GenuineRepairSource.Source source, Guid package, Guid item, FieldTaskStartOrigin first,
        string startedVersion, FieldPositionProofInputFact position)
    {
        var physicalStart = await db.Set<RepairExecutionStart>().AsNoTracking().SingleAsync(row => row.ItemId == item);
        var finished = await repairs.FinishExecutionAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project,
            package, item, first.TaskId, new(Guid.NewGuid(), physicalStart.Id, Clock.GetUtcNow()), Key(), startedVersion), default);
        AssertStatus(finished, 201);
        var finish = await db.Set<RepairExecutionFinish>().AsNoTracking().SingleAsync(row => row.ItemId == item);
        var after = await VerifiedPhotoAsync(db, source, first.TaskId, "AFTER");
        var crew = new FieldAdmissionContext(source.Crew, UserRoleCode.RepairCrew, source.Crew, "DIRECT", true);
        var submitted = await field.ExecuteAsync(new(source.Project, first.TaskId, "submit",
            new FieldSubmissionInputFact(Guid.NewGuid(), first.Id, null,
                [new("depth", "DepressionDepth", 0, "KNOWN", null, "LENGTH", "mm", null, null, "on road", "depth gauge", "depth measurement")],
                [new(Guid.NewGuid(), after.Id, "AFTER", after.Checksum, after.MimeType, after.UploadedAt, "POST_REPAIR_CAPTURE")],
                position, "REPAIR_CLAIM", true, null), Key(), await TaskVersionAsync(db, first.TaskId), crew),
            Guard(db, source, source.Crew, UserRoleCode.RepairCrew), default);
        Assert.True(submitted.Status == 201, $"Field submission returned {submitted.Status}/{submitted.Code}.");
        var intake = await db.Set<FieldInspectionSubmission>().AsNoTracking().SingleAsync(row => row.TaskId == first.TaskId);
        var attempt = await repairs.SubmitAttemptAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, package,
            item, first.TaskId, new(intake.Id, intake.ContentHash, finish.Id), Key(), await ItemVersionAsync(db, item)), default);
        AssertStatus(attempt, 201);
        var reviewed = await repairs.ReviewAttemptAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, package,
            item, first.TaskId, new(intake.Id, "ACCEPT", "Verified post-repair evidence"), Key(), attempt.Version!), default);
        AssertStatus(reviewed, 201);
        var confirmed = await repairs.ConfirmFinalAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, package,
            item, new("Confirmed Fast Track completion"), Key(), reviewed.Version!), default);
        AssertStatus(confirmed, 201);
        var obligation = await db.RepairItems.Where(row => row.Id == item).Select(row => row.ObligationId).SingleAsync();
        Assert.True((await db.RepairObligations.AsNoTracking().SingleAsync(row => row.Id == obligation)).IsResolved);
    }

    private static async Task<StoredFile> VerifiedPhotoAsync(RoadGuardDbContext db, H4GenuineRepairSource.Source source,
        Guid target, string purpose)
    {
        var now = Clock.GetUtcNow();
        var photo = StoredFile.Create(Guid.NewGuid(), "private/observation/" + Guid.NewGuid(), "evidence.jpg",
            "image/jpeg", 4, new string('d', 64), source.Crew, now, null);
        var session = UploadSession.Create(Guid.NewGuid(), photo.Id, source.Crew, photo.StorageUri, purpose, photo.MimeType,
            photo.SizeBytes, photo.Checksum, 8388608, now.AddHours(24));
        session.StartUploading("fixture", now);
        db.AddRange(photo, session, FileScope.Create(Guid.NewGuid(), photo.Id, source.Project, target, source.Crew, purpose, now));
        await db.SaveChangesAsync();
        session.StartVerification(Convert.ToBase64String(session.RowVersion), now);
        await db.SaveChangesAsync();
        session.MarkVerified();
        await db.SaveChangesAsync();
        return photo;
    }

    private static RepairFieldMeasurementData Depth() => new("depth", "DepressionDepth", 1, "KNOWN", null,
        "LENGTH", "mm", null, null, "on road", "depth gauge", "depth measurement");
    private static Func<CancellationToken, Task<bool>> Guard(RoadGuardDbContext db, H4GenuineRepairSource.Source source,
        Guid actor, UserRoleCode role) => async token => await new ProjectScopeGuard(new ProjectMembershipReadModel(db), Clock)
            .AuthorizeAsync(actor, role, source.Project, token) is not null;
    private static async Task<string> TaskVersionAsync(RoadGuardDbContext db, Guid id) => Convert.ToBase64String(
        await db.FieldInspectionTasks.Where(row => row.Id == id).Select(row => row.RowVersion).SingleAsync());
    private static async Task<string> ItemVersionAsync(RoadGuardDbContext db, Guid id) => Convert.ToBase64String(
        await db.RepairItems.Where(row => row.Id == id).Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync());
    private static void AssertStatus(RepairWorkflowResult result, int expected) =>
        Assert.True(result.Status == expected, $"Expected {expected}, received {result.Status}/{result.Code}.");
    private static string Key() => Guid.NewGuid().ToString();
}
