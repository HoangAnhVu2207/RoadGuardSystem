using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Services.Messaging;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

[Collection(AuthenticationApiFixture.Name)]
public sealed partial class FieldPointExecutionHttpTests(AuthenticationSqlServerFixture sql)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    [Fact]
    public async Task NormalCoordinationHttpKeepsCookieCsrfStrongVersionsAndRoleBoundaries()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        using var pm = await Login(factory, source.Pm); using var crew = await Login(factory, source.Crew);
        using var sup = await Login(factory, source.Supervisor); using var anonymous = factory.CreateClient();
        var project = $"/api/v1/projects/{source.Project}";
        var groups = project + "/normal-dispatch-groups";
        using var list = await pm.GetAsync(groups);
        Assert.Empty((await Body(list, HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
        Assert.True(list.Headers.CacheControl?.NoStore);
        using var noAuth = await anonymous.GetAsync(groups); await Body(noAuth, HttpStatusCode.Unauthorized);
        using var wrongProject = await pm.GetAsync($"/api/v1/projects/{Guid.NewGuid()}/normal-dispatch-groups");
        await Body(wrongProject, HttpStatusCode.Forbidden);
        using var candidates = await crew.GetAsync(project + "/normal-dispatch-candidates");
        await Body(candidates, HttpStatusCode.Forbidden);
        var input = new { name = "No mutation on invalid/precondition-denied requests", members = Array.Empty<object>() };
        using var noKey = await pm.PostAsJsonAsync(groups, input); await Body(noKey, HttpStatusCode.PreconditionRequired);
        using var wrongRole = await Post(sup, groups, input); await Body(wrongRole, HttpStatusCode.Forbidden);
        var context = project + $"/repair-packages/{Guid.NewGuid()}/items/{Guid.NewGuid()}/grouping-contexts";
        var contextInput = new { sourceSubmissionId = Guid.NewGuid(), sourceHash = new string('a', 64), roadPart = "MAIN", methodCode = "PATCH", isUrgent = false, reason = "Valid shape; no source is fabricated" };
        using var missingVersion = await Post(sup, context, contextInput);
        await Body(missingVersion, HttpStatusCode.PreconditionRequired);
        using var weakVersion = await Post(sup, context, contextInput, "W/\"AAAAAAAAAAA=\"");
        await Body(weakVersion, HttpStatusCode.BadRequest);
        pm.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var csrf = await Post(pm, groups, input);
        Assert.Equal("csrf_failed", (await Body(csrf, HttpStatusCode.Forbidden)).GetProperty("code").GetString());
        await WebCookieTestClient.RefreshCsrf(pm);
        Assert.False(await db.Set<NormalDispatchGroup>().AnyAsync(x => x.ProjectId == source.Project));
    }

    private sealed class PointClock : TimeProvider
    {
        public DateTimeOffset? Advanced { get; set; }
        public override DateTimeOffset GetUtcNow() => Advanced ?? DateTimeOffset.UtcNow;
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("source-unpublished")]
    [InlineData("source-unlink-before-start")]
    [InlineData("pm-stop")]
    [InlineData("pm-stop-supplement")]
    [InlineData("incident-normal")]
    [InlineData("incident-source-rejected")]
    [InlineData("result-rejected")]
    [InlineData("legacy-grant")]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("two-measurements")]
    [InlineData("cross-point-photo")]
    [InlineData("stale-version")]
    public async Task ActualPrivateUploadsAndPointExecutionKeepParentSourceAndReviewIndependent(string condition)
    {
        await using var storage = await OwnedWebMinio.StartAsync(createBucket: true);
        var clock = new PointClock();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services =>
            {
                storage.Configure(services); services.AddSingleton<TimeProvider>(clock);
                // Invoke the real dispatcher below without racing its background scheduler for the same lease.
                foreach (var worker in services.Where(x => x.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) &&
                    x.ImplementationType == typeof(RoadGuardSystem.API.Workers.H6NotificationWorker)).ToArray()) services.Remove(worker);
            }, allowExternalStorage: true);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var old = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = old.Keys;
        using var crew = await Login(factory, source.Crew); using var pm = await Login(factory, source.Pm);
        using var sup = await Login(factory, source.Supervisor);
        var project = $"/api/v1/projects/{source.Project}";
        var defect = await db.Defects.AsNoTracking().SingleAsync(x => x.Id == source.Defect);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        using var taskCreated = await Post(pm, project + "/field-inspection-tasks", new
        {
            defectId = source.Defect,
            defectVersion,
            sourceKind = "REPORTER",
            routeVersionId = source.Route,
            segmentSetId = source.Set,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 1,
            measurementScope = "{}",
            assignedToUserId = source.Crew,
            dueAt = DateTimeOffset.UtcNow.AddDays(1)
        });
        var task = (await Body(taskCreated, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var parent = project + $"/field-inspection-tasks/{task}";
        using var accepted = await Post(crew, parent + "/accept", new { reason = "Owned new point parent" }, taskCreated.Headers.ETag!.Tag);
        await Body(accepted, HttpStatusCode.Created);
        using var parentBeforeStart = await crew.GetAsync(parent);
        using var parentStarted = await Post(crew, parent + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, parentBeforeStart.Headers.ETag!.Tag);
        await Body(parentStarted, HttpStatusCode.Created);
        await FinishPreviousRepair(db, source, old);
        var assignment = await db.FieldInspectionAssignments.AsNoTracking().SingleAsync(x => x.FieldInspectionTaskId == task && x.Status == FieldInspectionAssignmentStatus.Active);
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().SingleAsync(x => x.ProjectId == source.Project);
        var segment = await db.RoadSegments.AsNoTracking().SingleAsync(x => x.SegmentSetId == source.Set);
        using var parentView = await crew.GetAsync(parent);
        var scope = new RoadGuardSystem.Repositories.Repairs.RepairActualScopeData(source.Road, source.Route, source.Set, null, null, 1.2m, 1.6m, .2m, .6m);
        var grantInput = new FieldDiscoveryGrantInput(assignment.Id, policy.Id, segment.Id, scope, "Pinned point repair procedure",
            assignment.AssignedAt, DateTimeOffset.UtcNow.AddHours(2));
        using var grantCreated = await Post(pm, parent + (condition == "legacy-grant" ? "/observation-grants" : "/point-execution-grants"), grantInput, parentView.Headers.ETag!.Tag);
        var granted = await Body(grantCreated, HttpStatusCode.Created);
        var grantBody = condition == "legacy-grant" ? granted : granted.GetProperty("grant");
        var grant = grantBody.GetProperty("id").GetGuid();
        using var listed = await crew.GetAsync(parent + "/point-execution-grants");
        var permitted = await Body(listed, HttpStatusCode.OK);
        Assert.Equal(condition == "legacy-grant" ? 0 : 1, permitted.GetArrayLength());
        var taskCount = await db.FieldInspectionTasks.CountAsync(); var assignmentCount = await db.FieldInspectionAssignments.CountAsync();
        var pointId = Guid.NewGuid(); var pointPath = project + $"/field-repair-points/{pointId}";
        using var recorded = await Post(crew, parent + "/repair-points", new { clientObservationId = pointId, assignmentId = assignment.Id }, parentView.Headers.ETag!.Tag);
        await Body(recorded, HttpStatusCode.Created);
        var before = new List<FieldPointPhotoInput>(); var measured = new List<FieldPointPhotoInput>();
        for (var i = 0; i < 3; i++)
        {
            before.Add(await Upload(factory, crew, source.Project, pointId, "BEFORE", (byte)(10 + i)));
            if (condition != "two-measurements" || i < 2)
                measured.Add(await Upload(factory, crew, source.Project, pointId, "MEASUREMENT", (byte)(20 + i)));
        }
        var sourceInput = new FieldDiscoverySubmitInput(Guid.NewGuid(), grant, "Owned newly discovered point", defect.DefectTypeCode,
            DefectSeverity.Low, DateTimeOffset.UtcNow,
            new("POSITION_CHECKLIST", "SEGMENT_MARKINGS_CONFIRMED", null, null, ObservedSegmentId: segment.Id, ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1.4), scope,
            [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null, "on road", "depth gauge", "measurement", "FIELD")],
            new() { ["DANGER"] = false }, [], policy.ChecklistVersion);
        var assessmentInput = new FieldPointAssessmentInput(sourceInput.OriginId, sourceInput, before.Concat(measured).ToArray());
        if (condition == "cross-point-photo")
        {
            var other = Guid.NewGuid();
            using var otherCreated = await Post(crew, parent + "/repair-points", new { clientObservationId = other, assignmentId = assignment.Id }, parentView.Headers.ETag!.Tag);
            await Body(otherCreated, HttpStatusCode.Created);
            var foreign = await Upload(factory, crew, source.Project, other, "MEASUREMENT", 88);
            assessmentInput = assessmentInput with { Photos = before.Concat(measured.Skip(1)).Append(foreign).ToArray() };
        }
        using var assessed = await Post(crew, pointPath + "/assessments", assessmentInput, recorded.Headers.ETag!.Tag);
        if (condition == "cross-point-photo")
        {
            Assert.Equal("evidence_scope_mismatch", (await Body(assessed, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            Assert.Equal("RECORDED", (await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId)).State);
            return;
        }
        var assessment = await Body(assessed, HttpStatusCode.Created);
        if (condition == "legacy-grant") Assert.Contains(assessment.GetProperty("reasonCodes").EnumerateArray(), x => x.GetString() == "POINT_MEASURE_ONLY");
        else if (condition == "two-measurements") Assert.Contains(assessment.GetProperty("reasonCodes").EnumerateArray(), x => x.GetString() == "POINT_MEASUREMENT_COUNT_INVALID");
        else Assert.Empty(assessment.GetProperty("reasonCodes").EnumerateArray());
        Assert.Equal("ASSESSED", (await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId)).State);
        var assessmentId = assessment.GetProperty("entryId").GetGuid();
        if (condition == "source-unpublished")
        {
            using var prematureStart = await Post(crew, pointPath + "/starts", new FieldPointExecutionInput(Guid.NewGuid(), assessmentId), assessed.Headers.ETag!.Tag);
            Assert.Equal("point_source_publication_required", (await Body(prematureStart, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            Assert.Null((await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId)).StartOriginId);
            return;
        }
        var publicationInput = sourceInput with { OriginId = Guid.NewGuid(), Evidence = before.Select(x => new FieldDiscoveryPhotoInput(x.FileId, x.ChecksumSha256, null, null, x.CapturedAt)).ToArray() };
        if (condition == "valid")
        {
            using var legacyCreated = await Post(crew, parent + "/observations", new FieldDiscoveryDraftInput(Guid.NewGuid()));
            var legacyId = (await Body(legacyCreated, HttpStatusCode.Created)).GetProperty("id").GetGuid();
            var legacyPhoto = await Upload(factory, crew, source.Project, legacyId, "BEFORE", 92);
            var legacyInput = publicationInput with
            {
                OriginId = Guid.NewGuid(),
                Evidence = [new(legacyPhoto.FileId, legacyPhoto.ChecksumSha256, null, null, legacyPhoto.CapturedAt)]
            };
            using var legacySubmitted = await Post(crew, project + $"/field-observations/{legacyId}/submissions", legacyInput, legacyCreated.Headers.ETag!.Tag);
            var legacySource = await Body(legacySubmitted, HttpStatusCode.Created);
            Assert.Equal("PENDING_PM", legacySource.GetProperty("state").GetString());
            Assert.Equal("FIELD_POINT_WORKFLOW_REQUIRED", Assert.Single(legacySource.GetProperty("reasonCodes").EnumerateArray()).GetString());
            using var legacyDecision = await Post(pm, project + $"/field-observations/{legacyId}/decisions",
                new FieldDiscoveryDecisionInput(Guid.NewGuid(), "KEEP_NEW", "Source review does not convert point capability into legacy execution", null), legacySubmitted.Headers.ETag!.Tag);
            var acceptedLegacySource = await Body(legacyDecision, HttpStatusCode.Created);
            Assert.Equal("KEEP_NEW", acceptedLegacySource.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, acceptedLegacySource.GetProperty("repair").ValueKind);
            var retainedLegacy = await new RoadGuardSystem.Repositories.Implementations.Retention.Huy02InspectionRetentionContributor(db)
                .ReadAsync(legacyPhoto.FileId, default);
            Assert.Contains(retainedLegacy.References, x => x.Kind == "FIELD_DISCOVERY_EVIDENCE" && x.ProjectId == source.Project);
            var sourceOnlyPhoto = await Upload(factory, crew, source.Project, pointId, "BEFORE", 93);
            publicationInput = publicationInput with
            {
                Evidence = [.. publicationInput.Evidence!, new(sourceOnlyPhoto.FileId, sourceOnlyPhoto.ChecksumSha256, null, null, sourceOnlyPhoto.CapturedAt)]
            };
            Assert.Equal(taskCount, await db.FieldInspectionTasks.CountAsync());
            Assert.Equal(assignmentCount, await db.FieldInspectionAssignments.CountAsync());
        }
        using var pointView = await crew.GetAsync(pointPath);
        var sourceVersion = (await Body(pointView, HttpStatusCode.OK)).GetProperty("sourceVersion").GetString()!;
        using var published = await Post(crew, pointPath + "/source-submissions", publicationInput, Quote(sourceVersion));
        Assert.Equal("PENDING_PM", (await Body(published, HttpStatusCode.Created)).GetProperty("state").GetString());
        using var current = await crew.GetAsync(pointPath);
        Assert.Equal("ASSESSED", (await Body(current, HttpStatusCode.OK)).GetProperty("state").GetString());
        if (condition == "source-unlink-before-start")
        {
            using var acceptedSource = await Post(pm, project + $"/field-observations/{pointId}/decisions",
                new FieldDiscoveryDecisionInput(Guid.NewGuid(), "KEEP_NEW", "Review this source independently before any point START", null), published.Headers.ETag!.Tag);
            var acceptedBody = await Body(acceptedSource, HttpStatusCode.Created);
            var originalDefect = acceptedBody.GetProperty("defectId").GetGuid();
            var decisionId = acceptedBody.GetProperty("history").EnumerateArray().Single(x => x.GetProperty("kind").GetString() == "DECISION").GetProperty("id").GetGuid();
            using var currentPoint = await pm.GetAsync(pointPath);
            var correctionRetention = new RoadGuardSystem.Repositories.Implementations.Retention.Huy02InspectionRetentionContributor(db);
            var referencesBeforeCorrection = await correctionRetention.ReadAsync(before[0].FileId, default);
            var sourceInputCorrection = new FieldPointSourceCorrectionInput(Guid.NewGuid(), decisionId, "UNLINK",
                "Reopen only source review without deleting the created Defect or resetting task authority", acceptedBody.GetProperty("version").GetString()!);
            var racingCorrections = await Task.WhenAll(
                Post(pm, pointPath + "/source-corrections", sourceInputCorrection, currentPoint.Headers.ETag!.Tag),
                Post(pm, pointPath + "/source-corrections", sourceInputCorrection with { OriginId = Guid.NewGuid() }, currentPoint.Headers.ETag!.Tag));
            using var winner = racingCorrections.Single(x => x.StatusCode == HttpStatusCode.Created);
            using var loser = racingCorrections.Single(x => x.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal("PENDING_PM", (await Body(winner, HttpStatusCode.Created)).GetProperty("state").GetString());
            Assert.Equal("concurrency_conflict", (await Body(loser, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            Assert.Equal(1, await db.Set<FieldDiscoveryEntry>().CountAsync(x => x.ObservationId == pointId && x.Kind == "CORRECTION"));
            Assert.True(await db.Defects.AnyAsync(x => x.Id == originalDefect));
            var referencesAfterCorrection = await correctionRetention.ReadAsync(before[0].FileId, default);
            Assert.Equal(referencesBeforeCorrection.References, referencesAfterCorrection.References);
            Assert.Contains(referencesAfterCorrection.References, x => x.Kind == "FIELD_DISCOVERY_EVIDENCE");
            Assert.Contains(referencesAfterCorrection.References, x => x.Kind == "FIELD_POINT_EVIDENCE");
            var retainedPoint = await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId);
            Assert.Equal("ASSESSED", retainedPoint.State); Assert.Null(retainedPoint.StartOriginId);
            Assert.Null(retainedPoint.OriginalWindowStartedAt); Assert.Null(retainedPoint.OriginalWindowExpiresAt);
            Assert.Equal(taskCount, await db.FieldInspectionTasks.CountAsync());
            Assert.Equal(assignmentCount, await db.FieldInspectionAssignments.CountAsync());
            return;
        }
        if (condition == "revoked")
        {
            using var revoked = await Post(pm, parent + $"/observation-grants/{grant}/revoke", new { reason = "Recheck current grant at point START" }, Quote(grantBody.GetProperty("version").GetString()!));
            await Body(revoked, HttpStatusCode.OK);
        }
        if (condition == "expired") clock.Advanced = DateTimeOffset.UtcNow.AddHours(3);
        var startOrigin = Guid.NewGuid(); var startKey = Guid.NewGuid().ToString();
        using var started = await Post(crew, pointPath + "/starts", new FieldPointExecutionInput(startOrigin, assessmentId),
            condition == "stale-version" ? recorded.Headers.ETag!.Tag : current.Headers.ETag!.Tag, startKey);
        if (condition is not ("valid" or "incident-normal" or "incident-source-rejected" or "result-rejected" or "pm-stop" or "pm-stop-supplement"))
        {
            var denial = await Body(started, HttpStatusCode.Conflict);
            Assert.Equal(condition == "stale-version" ? "concurrency_conflict" : "point_admission_denied", denial.GetProperty("code").GetString());
            if (condition != "stale-version")
            {
                var expected = condition switch { "legacy-grant" => "POINT_MEASURE_ONLY", "two-measurements" => "POINT_MEASUREMENT_COUNT_INVALID", "revoked" => "FIELD_GRANT_NOT_ACTIVE", _ => "POINT_ORIGINAL_WINDOW_NOT_ACTIVE" };
                Assert.Contains(denial.GetProperty("reasonCodes").EnumerateArray(), x => x.GetString() == expected);
            }
            Assert.False(await db.Set<FieldRepairPointEntry>().AnyAsync(x => x.PointId == pointId && x.Kind == "START"));
            Assert.Null((await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId)).StartOriginId);
            return;
        }
        var start = await Body(started, HttpStatusCode.Created);
        Assert.Equal("IN_PROGRESS", start.GetProperty("point").GetProperty("state").GetString());
        async Task AssertFormalReservation(Guid defectId, string expected)
        {
            var version = Convert.ToBase64String(await db.Defects.Where(x => x.Id == defectId).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
            using var duplicate = await Post(pm, project + "/repair-packages", new
            {
                defectId,
                defectVersion = version,
                obligations = new[] { new { kind = "FORMAL_REPAIR", mandatory = true, scope, reason = "Cannot duplicate point-owned work" } },
                reason = "Check native formal reservation against actual point"
            }, Quote(version));
            Assert.Equal(expected, (await Body(duplicate, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        }
        await AssertFormalReservation(source.Defect, "field_point_active_scope_conflict");
        using var parentBlocked = await Post(pm, parent + "/cancel", new { reason = "Must retain an unfinished point" }, parentView.Headers.ETag!.Tag);
        Assert.Equal("field_point_work_pending", (await Body(parentBlocked, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        using var replay = await Post(crew, pointPath + "/starts", new FieldPointExecutionInput(startOrigin, assessmentId), current.Headers.ETag!.Tag, startKey);
        Assert.Equal(start.GetRawText(), (await Body(replay, HttpStatusCode.Created)).GetRawText());
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        async Task ResolveIncident(HttpResponseMessage incidentResponse, bool sourceAlreadyReviewed = false)
        {
            var incident = await Body(incidentResponse, HttpStatusCode.Created);
            var incidentId = incident.GetProperty("entryId").GetGuid();
            Assert.Equal("INCIDENT_REVIEW", incident.GetProperty("point").GetProperty("state").GetString());
            var disposition = condition is "incident-source-rejected" or "pm-stop-supplement" ? "SOURCE_REJECTED" : "NORMAL_REQUIRED";
            using var pendingPoint = await pm.GetAsync(pointPath);
            var pending = await Body(pendingPoint, HttpStatusCode.OK);
            var input = new FieldPointDispositionInput(Guid.NewGuid(), incidentId, disposition,
                "Stop this execution without claiming success; preserve source and all performed work", pending.GetProperty("sourceVersion").GetString()!);
            using var deniedSup = await Post(sup, pointPath + "/dispositions", input, pendingPoint.Headers.ETag!.Tag);
            await Body(deniedSup, HttpStatusCode.Forbidden);
            if (!sourceAlreadyReviewed)
            {
                using var undecided = await Post(pm, pointPath + "/dispositions", input, pendingPoint.Headers.ETag!.Tag);
                Assert.Equal("point_source_decision_required", (await Body(undecided, HttpStatusCode.Conflict)).GetProperty("code").GetString());
                using var decision = await Post(pm, project + $"/field-observations/{pointId}/decisions",
                    new FieldDiscoveryDecisionInput(Guid.NewGuid(), disposition == "SOURCE_REJECTED" ? "REJECT" : "KEEP_NEW",
                        "Explicitly review the source independently of the incident", null), Quote(pending.GetProperty("sourceVersion").GetString()!));
                await Body(decision, HttpStatusCode.Created);
            }
            using var latest = await pm.GetAsync(pointPath);
            var currentPoint = await Body(latest, HttpStatusCode.OK);
            input = input with { SourceVersion = currentPoint.GetProperty("sourceVersion").GetString()! };
            using var wrongIncident = await Post(pm, pointPath + "/dispositions", input with { IncidentId = Guid.NewGuid() }, latest.Headers.ETag!.Tag);
            Assert.Equal("point_incident_required", (await Body(wrongIncident, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            var key = Guid.NewGuid().ToString();
            using var resolved = await Post(pm, pointPath + "/dispositions", input, latest.Headers.ETag!.Tag, key);
            var resolution = await Body(resolved, HttpStatusCode.Created);
            Assert.Equal(disposition, resolution.GetProperty("point").GetProperty("state").GetString());
            using var repeated = await Post(pm, pointPath + "/dispositions", input, latest.Headers.ETag!.Tag, key);
            Assert.Equal(resolution.GetRawText(), (await Body(repeated, HttpStatusCode.Created)).GetRawText());
            Assert.Equal("true", Assert.Single(repeated.Headers.GetValues("Idempotency-Replayed")));
            using var falseFinish = await Post(crew, pointPath + "/finishes", new FieldPointExecutionInput(Guid.NewGuid(), startOrigin), resolved.Headers.ETag!.Tag);
            await Body(falseFinish, HttpStatusCode.Conflict);
            var stored = await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId);
            Assert.Equal(disposition, stored.State); Assert.Equal(startOrigin, stored.StartOriginId);
            Assert.Null(stored.ConfirmedAt); Assert.Null(stored.ConfirmedDefectId);
            if (condition is "incident-source-rejected" or "pm-stop" or "pm-stop-supplement") { Assert.Null(stored.FinishedAt); Assert.Null(stored.FinishOriginId); }
            Assert.Equal(taskCount, await db.FieldInspectionTasks.CountAsync());
            Assert.Equal(assignmentCount, await db.FieldInspectionAssignments.CountAsync());
            if (condition == "pm-stop")
            {
                using var freshParent = await crew.GetAsync(parent);
                var nextId = Guid.NewGuid();
                using var nextPoint = await Post(crew, parent + "/repair-points", new { clientObservationId = nextId, assignmentId = assignment.Id }, freshParent.Headers.ETag!.Tag);
                await Body(nextPoint, HttpStatusCode.Created);
                var captures = new List<FieldPointPhotoInput>();
                for (var i = 0; i < 3; i++)
                {
                    captures.Add(await Upload(factory, crew, source.Project, nextId, "BEFORE", (byte)(110 + i)));
                    captures.Add(await Upload(factory, crew, source.Project, nextId, "MEASUREMENT", (byte)(120 + i)));
                }
                var nextSource = sourceInput with { OriginId = Guid.NewGuid() };
                using var reassessed = await Post(crew, project + $"/field-repair-points/{nextId}/assessments",
                    new FieldPointAssessmentInput(nextSource.OriginId, nextSource, captures.ToArray()), nextPoint.Headers.ETag!.Tag);
                Assert.Empty((await Body(reassessed, HttpStatusCode.Created)).GetProperty("reasonCodes").EnumerateArray());
                Assert.Null((await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == nextId)).StartOriginId);
            }
            if (disposition == "NORMAL_REQUIRED")
            {
                var defectId = currentPoint.GetProperty("defectId").GetGuid();
                var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == defectId).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
                using var normalPackage = await Post(pm, project + "/repair-packages", new
                {
                    defectId,
                    defectVersion,
                    obligations = new[] { new { kind = "FORMAL_REPAIR", mandatory = true, scope, reason = "Actual remaining work after non-success point disposition" } },
                    reason = "Continue via the official native repair workflow"
                }, Quote(defectVersion));
                var package = await Body(normalPackage, HttpStatusCode.Created);
                var obligation = await db.RepairObligations.AsNoTracking().SingleAsync(x => x.DefectId == defectId);
                Assert.False(obligation.IsResolved);
                using var normalProposal = await Post(pm, project + $"/repair-packages/{package.GetProperty("id").GetGuid()}/items", new
                {
                    obligationId = obligation.Id,
                    mode = "NORMAL",
                    repairPlan = "Full NORMAL continuation",
                    checklistVersion = policy.ChecklistVersion,
                    reason = "SUP approval remains mandatory"
                }, normalPackage.Headers.ETag!.Tag);
                var item = await Body(normalProposal, HttpStatusCode.Created);
                Assert.Equal("Normal", item.GetProperty("mode").GetString());
                Assert.Equal("AwaitingApproval", item.GetProperty("state").GetString());
                Assert.Equal(taskCount, await db.FieldInspectionTasks.CountAsync());
            }
            var reopening = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dbo.FieldRepairPoints SET State='IN_PROGRESS' WHERE Id={pointId}"));
            Assert.Equal(53323, reopening.Number);
            var retainedSignedPoints = await db.Set<RoadGuardSystem.BusinessObjects.Offline.OfflineOperationBinding>()
                .AnyAsync(x => x.Kind.StartsWith("POINT_"));
            var destructive = await Assert.ThrowsAsync<SqlException>(() => db.Database.GetService<IMigrator>()
                .MigrateAsync("20261219215131_NormalDispatchGroups"));
            Assert.Equal(retainedSignedPoints ? 53325 : 53324, destructive.Number);
            // EF commits each successfully downgraded migration separately. Restore safe empty extensions after the actual guard stops history deletion.
            await db.Database.GetService<IMigrator>().MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            db.ChangeTracker.Clear();
            var noticeIds = await db.OutboxMessages.Where(x => x.PayloadJson.Contains(pointId.ToString()) && x.MessageType.StartsWith("field.point.")).Select(x => x.Id).ToArrayAsync();
            foreach (var noticeId in noticeIds)
            {
                db.ChangeTracker.Clear();
                var notice = await db.OutboxMessages.SingleAsync(x => x.Id == noticeId);
                var fence = Guid.NewGuid();
                notice.AcquireLease("h6:" + fence.ToString("N"), DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2), 32);
                await db.SaveChangesAsync();
                var claim = new H6Claim(notice.Id, notice.MessageType, notice.OccurredAtUtc, notice.PayloadJson, fence,
                    notice.LeaseExpiresAtUtc!.Value, notice.DeliveryAttemptCount);
                var dispatcher = new H6NotificationDispatchRepository(db, TimeProvider.System);
                var dispatched = await dispatcher.DispatchAsync(claim,
                    H6NotificationCatalog.Parse(claim.Id, claim.MessageType, claim.OccurredAtUtc, claim.PayloadJson), default);
                Assert.Equal("COMMITTED", dispatched.Status); Assert.Equal(1, dispatched.Delivered);
            }
            db.ChangeTracker.Clear();
            var delivered = await db.Notifications.AsNoTracking().Where(x => x.SourceEntityId == pointId).ToArrayAsync();
            Assert.Equal(condition == "result-rejected" ? 3 : 2, delivered.Length);
            Assert.DoesNotContain(delivered, x => x.RecipientUserId == source.Supervisor);
            using var retained = await pm.GetAsync(pointPath + "/history");
            var history = await Body(retained, HttpStatusCode.OK);
            Assert.Single(history.GetProperty("entries").EnumerateArray().Where(x => x.GetProperty("kind").GetString() == "DISPOSITION"));
            var parentStart = await db.Set<FieldTaskStartOrigin>().AsNoTracking().SingleAsync(x => x.TaskId == task);
            using var parentNow = await pm.GetAsync(parent);
            using var cancel = await Post(pm, parent + "/cancel", new
            {
                reason = "Point work explicitly disposed; parent retains its own performed-work handover",
                handover = new { startOriginId = parentStart.Id, performedPortionState = "PARTIAL", summary = "Point history retained; NORMAL continuation is separate", submissionIds = Array.Empty<Guid>() }
            }, parentNow.Headers.ETag!.Tag);
            await Body(cancel, HttpStatusCode.Created);
        }
        if (condition is "pm-stop" or "pm-stop-supplement")
        {
            if (condition == "pm-stop-supplement")
            {
                using var supplement = await Post(pm, project + $"/field-observations/{pointId}/decisions",
                    new FieldDiscoveryDecisionInput(Guid.NewGuid(), "REQUEST_SUPPLEMENT", "Request source clarification before Crew became unavailable", null), published.Headers.ETag!.Tag);
                await Body(supplement, HttpStatusCode.Created);
            }
            using var currentStop = await pm.GetAsync(pointPath);
            var stopInput = new FieldPointStopInput(Guid.NewGuid(), startOrigin, "Crew unavailable; stop actual work without impersonating Crew or inventing FINISH");
            using var wrongRoleStop = await Post(crew, pointPath + "/stop-orders", stopInput, currentStop.Headers.ETag!.Tag);
            await Body(wrongRoleStop, HttpStatusCode.Forbidden);
            using var wrongStart = await Post(pm, pointPath + "/stop-orders", stopInput with { StartOriginId = Guid.NewGuid() }, currentStop.Headers.ETag!.Tag);
            await Body(wrongStart, HttpStatusCode.Conflict);
            var stopKey = Guid.NewGuid().ToString();
            using var stopped = await Post(pm, pointPath + "/stop-orders", stopInput, currentStop.Headers.ETag!.Tag, stopKey);
            var stopBody = await Body(stopped, HttpStatusCode.Created);
            var storedStop = await db.Set<FieldRepairPointEntry>().AsNoTracking().SingleAsync(x => x.Id == stopBody.GetProperty("entryId").GetGuid());
            Assert.Equal("STOP_ORDER", storedStop.Kind); Assert.Equal(source.Pm, storedStop.ActorId);
            using var replayStop = await Post(pm, pointPath + "/stop-orders", stopInput, currentStop.Headers.ETag!.Tag, stopKey);
            Assert.Equal(stopBody.GetRawText(), (await Body(replayStop, HttpStatusCode.Created)).GetRawText());
            await ResolveIncident(stopped); return;
        }
        if (condition is "incident-normal" or "incident-source-rejected")
        {
            var incidentVersion = started.Headers.ETag!.Tag;
            var incidentPhotos = new List<FieldPointPhotoInput>();
            if (condition == "incident-normal")
            {
                using var physicalFinish = await Post(crew, pointPath + "/finishes", new FieldPointExecutionInput(Guid.NewGuid(), startOrigin), incidentVersion);
                await Body(physicalFinish, HttpStatusCode.Created); incidentVersion = physicalFinish.Headers.ETag!.Tag;
                incidentPhotos.Add(await Upload(factory, crew, source.Project, pointId, "AFTER", 99));
            }
            var incidentInput = new FieldPointIncidentInput(Guid.NewGuid(), startOrigin, "Unsafe or defective work: stop; no acceptance claimed", incidentPhotos.ToArray());
            using var badDependency = await Post(crew, pointPath + "/incidents", incidentInput with { StartOriginId = Guid.NewGuid() }, incidentVersion);
            await Body(badDependency, HttpStatusCode.Conflict);
            using var incident = await Post(crew, pointPath + "/incidents", incidentInput, incidentVersion);
            await Body(incident, HttpStatusCode.Created);
            foreach (var photo in incidentPhotos.Concat(measured))
            {
                using var pmPhoto = await pm.GetAsync($"/api/v1/files/{photo.FileId}/content");
                Assert.Equal(HttpStatusCode.OK, pmPhoto.StatusCode);
                using var supPhoto = await sup.GetAsync($"/api/v1/files/{photo.FileId}/content");
                Assert.Equal(HttpStatusCode.Forbidden, supPhoto.StatusCode);
            }
            await ResolveIncident(incident); return;
        }
        using var lateBefore = await Post(crew, "/api/v1/uploads", UploadBody(source.Project, pointId, FieldDiscovery.PhotoPurpose, [255, 216, 255, 77]));
        Assert.Equal(HttpStatusCode.Forbidden, lateBefore.StatusCode);
        var finishOrigin = Guid.NewGuid();
        using var finished = await Post(crew, pointPath + "/finishes", new FieldPointExecutionInput(finishOrigin, startOrigin), started.Headers.ETag!.Tag);
        await Body(finished, HttpStatusCode.Created);
        var after = new List<FieldPointPhotoInput>();
        for (var i = 0; i < 3; i++) after.Add(await Upload(factory, crew, source.Project, pointId, "AFTER", (byte)(30 + i)));
        var resultInput = new FieldPointResultInput(Guid.NewGuid(), assessmentId, startOrigin, finishOrigin, before.Concat(measured).Concat(after).ToArray());
        using var submitted = await Post(crew, pointPath + "/submissions", resultInput, finished.Headers.ETag!.Tag);
        var submission = await Body(submitted, HttpStatusCode.Created); var submissionId = submission.GetProperty("entryId").GetGuid();
        using var sourceNotVerified = await Post(pm, pointPath + "/reviews", new FieldPointReviewInput(Guid.NewGuid(), submissionId, "ACCEPT", "Cannot skip source verification"), submitted.Headers.ETag!.Tag);
        Assert.Equal("point_source_verification_required", (await Body(sourceNotVerified, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        using var sourceDecision = await Post(pm, project + $"/field-observations/{pointId}/decisions",
            new FieldDiscoveryDecisionInput(Guid.NewGuid(), "KEEP_NEW", "Actually reviewed source evidence", null), published.Headers.ETag!.Tag);
        await Body(sourceDecision, HttpStatusCode.Created);
        using var resultVersion = await pm.GetAsync(pointPath);
        if (condition == "result-rejected")
        {
            using var rejected = await Post(pm, pointPath + "/reviews", new FieldPointReviewInput(Guid.NewGuid(), submissionId, "REJECT", "Actual result failed review; preserve performed finish and evidence"), resultVersion.Headers.ETag!.Tag);
            await ResolveIncident(rejected, sourceAlreadyReviewed: true); return;
        }
        using var supDenied = await Post(sup, pointPath + "/reviews", new FieldPointReviewInput(Guid.NewGuid(), submissionId, "ACCEPT", "SUP cannot finalize FT"), resultVersion.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.Forbidden, supDenied.StatusCode);
        using var reviewed = await Post(pm, pointPath + "/reviews", new FieldPointReviewInput(Guid.NewGuid(), submissionId, "ACCEPT", "Reviewed actual point result"), resultVersion.Headers.ETag!.Tag);
        var reviewId = (await Body(reviewed, HttpStatusCode.Created)).GetProperty("entryId").GetGuid();
        using var latestReview = await Post(pm, pointPath + "/reviews", new FieldPointReviewInput(Guid.NewGuid(), submissionId, "ACCEPT", "Current review supersedes the prior review version"), reviewed.Headers.ETag!.Tag);
        var latestReviewId = (await Body(latestReview, HttpStatusCode.Created)).GetProperty("entryId").GetGuid();
        using var staleReview = await Post(pm, pointPath + "/final-confirmation", new FieldPointFinalInput(Guid.NewGuid(), reviewId, "Cannot finalize an older review"), latestReview.Headers.ETag!.Tag);
        Assert.Equal("point_review_not_current", (await Body(staleReview, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        using var final = await Post(pm, pointPath + "/final-confirmation", new FieldPointFinalInput(Guid.NewGuid(), latestReviewId, "Final point confirmation"), latestReview.Headers.ETag!.Tag);
        var finalBody = await Body(final, HttpStatusCode.Created);
        Assert.Equal("CONFIRMED", finalBody.GetProperty("point").GetProperty("state").GetString());
        if (condition == "valid")
        {
            var contributor = new RoadGuardSystem.Repositories.Implementations.Retention.Huy02InspectionRetentionContributor(db);
            var projectFiles = await contributor.KnownProjectFilesAsync(source.Project, default);
            var sourceOnly = publicationInput.Evidence!.Last();
            Assert.Contains(sourceOnly.FileId, projectFiles);
            var sourceRetention = await contributor.ReadAsync(sourceOnly.FileId, default);
            Assert.Contains(sourceRetention.References, x => x.Kind == "FIELD_DISCOVERY_EVIDENCE" && x.ProjectId == source.Project);
            Assert.DoesNotContain(sourceRetention.References, x => x.Kind == "FIELD_POINT_EVIDENCE");
            var pointRetention = await contributor.ReadAsync(after[0].FileId, default);
            Assert.Contains(pointRetention.References, x => x.Kind == "FIELD_POINT_EVIDENCE" && x.ProjectId == source.Project);
            Assert.DoesNotContain(sourceOnly.FileId, await contributor.KnownProjectFilesAsync(Guid.NewGuid(), default));
            var again = await contributor.ReadAsync(sourceOnly.FileId, default);
            Assert.Equal(sourceRetention.References, again.References);
            using var initialStatistics = await pm.GetAsync(project + "/defect-statistics");
            var initialCounts = (await Body(initialStatistics, HttpStatusCode.OK)).GetProperty("statistics");
            var initialDefects = initialCounts.GetProperty("projectDistinctDefects").GetInt64();
            Assert.Equal(await db.Defects.LongCountAsync(x => x.ProjectId == source.Project), initialDefects);
            // New damage retains an explicit immutable predecessor and takes a new NORMAL authority.
            using var freshParent = await crew.GetAsync(parent);
            await Body(freshParent, HttpStatusCode.OK);
            var recurrenceId = Guid.NewGuid();
            using var nextPoint = await Post(crew, parent + "/repair-points", new FieldRepairPointCreateInput(recurrenceId, assignment.Id), freshParent.Headers.ETag!.Tag);
            var createdRecurrence = await Body(nextPoint, HttpStatusCode.Created);
            var recurrencePhoto = await Upload(factory, crew, source.Project, recurrenceId, "BEFORE", 94);
            var recurrenceSource = publicationInput with
            {
                OriginId = Guid.NewGuid(),
                ObservedAt = sourceInput.ObservedAt,
                Evidence = [new(recurrencePhoto.FileId, recurrencePhoto.ChecksumSha256, null, null, recurrencePhoto.CapturedAt)]
            };
            using var recurrencePublished = await Post(crew, project + $"/field-repair-points/{recurrenceId}/source-submissions", recurrenceSource,
                Quote(createdRecurrence.GetProperty("sourceVersion").GetString()!));
            await Body(recurrencePublished, HttpStatusCode.Created);
            var recurrenceDecision = new FieldDiscoveryDecisionInput(Guid.NewGuid(), "KEEP_NEW",
                "New observed damage after retained confirmation; preserve prior work and require new NORMAL authority", null,
                PreviousPointConfirmationId: finalBody.GetProperty("entryId").GetGuid());
            var recurrenceDecisionPath = project + $"/field-observations/{recurrenceId}/decisions";
            using var oldObservation = await Post(pm, recurrenceDecisionPath, recurrenceDecision, recurrencePublished.Headers.ETag!.Tag);
            Assert.Equal("point_recurrence_source_mismatch", (await Body(oldObservation, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var clarifyRecurrence = await Post(pm, recurrenceDecisionPath,
                new FieldDiscoveryDecisionInput(Guid.NewGuid(), "REQUEST_SUPPLEMENT", "Provide the newly observed source instead of the old observation claim", null), recurrencePublished.Headers.ETag!.Tag);
            await Body(clarifyRecurrence, HttpStatusCode.Created);
            using var refreshedRecurrence = await Post(crew, project + $"/field-repair-points/{recurrenceId}/source-submissions",
                recurrenceSource with { OriginId = Guid.NewGuid(), ObservedAt = DateTimeOffset.UtcNow }, clarifyRecurrence.Headers.ETag!.Tag);
            await Body(refreshedRecurrence, HttpStatusCode.Created);
            var recurrenceEtag = refreshedRecurrence.Headers.ETag!.Tag;
            using var unknownPredecessor = await Post(pm, recurrenceDecisionPath,
                recurrenceDecision with { PreviousPointConfirmationId = Guid.NewGuid() }, recurrenceEtag);
            Assert.Equal("point_recurrence_confirmation_unavailable", (await Body(unknownPredecessor, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var nonFinalPredecessor = await Post(pm, recurrenceDecisionPath,
                recurrenceDecision with { PreviousPointConfirmationId = latestReviewId }, recurrenceEtag);
            Assert.Equal("point_recurrence_confirmation_unavailable", (await Body(nonFinalPredecessor, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var invalidLink = await Post(pm, recurrenceDecisionPath,
                recurrenceDecision with { Decision = "LINK_EXISTING", DefectId = source.Defect, DefectVersion = defectVersion }, recurrenceEtag);
            await Body(invalidLink, HttpStatusCode.BadRequest);
            var recurrenceKey = Guid.NewGuid().ToString();
            using var recurrenceAccepted = await Post(pm, recurrenceDecisionPath, recurrenceDecision, recurrenceEtag, recurrenceKey);
            var recurrenceBody = await Body(recurrenceAccepted, HttpStatusCode.Created);
            var nextDefect = recurrenceBody.GetProperty("defectId").GetGuid();
            Assert.NotEqual(finalBody.GetProperty("point").GetProperty("defectId").GetGuid(), nextDefect);
            Assert.Contains(recurrenceBody.GetProperty("history").EnumerateArray(), x => x.GetProperty("kind").GetString() == "DECISION" &&
                x.GetProperty("payload").TryGetProperty("previousPointConfirmationId", out var predecessor) &&
                predecessor.GetGuid() == recurrenceDecision.PreviousPointConfirmationId);
            using var recurrenceReplay = await Post(pm, recurrenceDecisionPath, recurrenceDecision, recurrenceEtag, recurrenceKey);
            Assert.Equal(recurrenceBody.GetRawText(), (await Body(recurrenceReplay, HttpStatusCode.Created)).GetRawText());
            var nextVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == nextDefect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
            using var nextNormal = await Post(pm, project + "/repair-packages", new
            {
                defectId = nextDefect,
                defectVersion = nextVersion,
                obligations = new[] { new { kind = "FORMAL_REPAIR", mandatory = true, scope, reason = "New recurrence requires independent NORMAL planning and approval" } },
                reason = "Explicit new damage; no previous native decision or point is reused as a new execution authority"
            }, Quote(nextVersion));
            await Body(nextNormal, HttpStatusCode.Created);
            using var finalStatistics = await pm.GetAsync(project + "/defect-statistics");
            var finalCounts = (await Body(finalStatistics, HttpStatusCode.OK)).GetProperty("statistics");
            Assert.Equal(initialDefects + 1, finalCounts.GetProperty("projectDistinctDefects").GetInt64());
            Assert.Equal("CONFIRMED", (await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId)).State);
        }
        var pointDefect = finalBody.GetProperty("point").GetProperty("defectId").GetGuid();
        await AssertFormalReservation(pointDefect, "completed_scope_conflict");
        Assert.False(await db.RepairObligations.AnyAsync(x => x.DefectId == pointDefect));
        Assert.Equal(taskCount, await db.FieldInspectionTasks.CountAsync()); Assert.Equal(assignmentCount, await db.FieldInspectionAssignments.CountAsync());
        Assert.Equal(9, await db.Set<FieldRepairPointEvidence>().CountAsync(x => x.PointId == pointId && x.EntryId == submissionId));
        Assert.Equal(2, await db.OutboxMessages.CountAsync(x => x.PayloadJson.Contains(pointId.ToString()) && x.MessageType.StartsWith("field.point.")));
        using var historyRead = await pm.GetAsync(pointPath + "/history");
        var history = await Body(historyRead, HttpStatusCode.OK);
        Assert.Equal("ONLINE_SERVER_OBSERVED", history.GetProperty("executionTimeBasis").GetString());
        Assert.NotNull(historyRead.Headers.ETag); Assert.False(historyRead.Headers.ETag!.IsWeak);
        var entries = history.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(7, entries.Length);
        Assert.Equal(6, entries.Single(x => x.GetProperty("kind").GetString() == "ASSESSMENT").GetProperty("photos").GetArrayLength());
        Assert.Equal(9, entries.Single(x => x.GetProperty("kind").GetString() == "SUBMISSION").GetProperty("photos").GetArrayLength());
        using var crewHistory = await crew.GetAsync(pointPath + "/history"); await Body(crewHistory, HttpStatusCode.OK);
        using var supHistory = await sup.GetAsync(pointPath + "/history"); await Body(supHistory, HttpStatusCode.Forbidden);
        using var invalidHistoryCursor = await pm.GetAsync(pointPath + $"/history?afterEntryId={Guid.NewGuid()}");
        await Body(invalidHistoryCursor, HttpStatusCode.BadRequest);
        using var remainingHistory = await pm.GetAsync(pointPath + $"/history?afterEntryId={entries[0].GetProperty("id").GetGuid()}");
        Assert.Equal(6, (await Body(remainingHistory, HttpStatusCode.OK)).GetProperty("entries").GetArrayLength());
        var timelinePath = project + $"/reports/timeline?aggregateType=Project&aggregateId={source.Project}&pageSize=200";
        using var pmTimeline = await pm.GetAsync(timelinePath);
        var pmEvents = (await Body(pmTimeline, HttpStatusCode.OK)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(pmEvents, x => x.GetProperty("action").GetString() == "FIELD_POINT.START");
        using var supTimeline = await sup.GetAsync(timelinePath);
        var supEvents = (await Body(supTimeline, HttpStatusCode.OK)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(supEvents, x => x.GetProperty("action").GetString() == "FIELD_POINT.CONFIRMED");
        Assert.DoesNotContain(supEvents, x => x.GetProperty("action").GetString() == "FIELD_POINT.START");
        db.ChangeTracker.Clear();
        var noticeIds = await db.OutboxMessages.Where(x => x.PayloadJson.Contains(pointId.ToString()) && x.MessageType.StartsWith("field.point.")).Select(x => x.Id).ToArrayAsync();
        foreach (var noticeId in noticeIds)
        {
            db.ChangeTracker.Clear();
            var notice = await db.OutboxMessages.SingleAsync(x => x.Id == noticeId);
            var fence = Guid.NewGuid();
            notice.AcquireLease("h6:" + fence.ToString("N"), DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2), 32);
            await db.SaveChangesAsync();
            var claim = new H6Claim(notice.Id, notice.MessageType, notice.OccurredAtUtc, notice.PayloadJson, fence,
                notice.LeaseExpiresAtUtc!.Value, notice.DeliveryAttemptCount);
            var dispatcher = new H6NotificationDispatchRepository(db, TimeProvider.System);
            var dispatched = await dispatcher.DispatchAsync(claim,
                H6NotificationCatalog.Parse(claim.Id, claim.MessageType, claim.OccurredAtUtc, claim.PayloadJson), default);
            Assert.True(dispatched.Status == "COMMITTED", $"Point notification: {dispatched.Status}/{dispatched.ReasonCode}");
            Assert.Equal(1, dispatched.Delivered);
            var duplicateDelivery = await dispatcher.DispatchAsync(claim,
                H6NotificationCatalog.Parse(claim.Id, claim.MessageType, claim.OccurredAtUtc, claim.PayloadJson), default);
            Assert.Equal("COMMITTED", duplicateDelivery.Status);
            Assert.Equal(dispatched.OccurrenceId, duplicateDelivery.OccurrenceId);
            Assert.Equal(0, duplicateDelivery.Delivered);
        }
        db.ChangeTracker.Clear();
        var deliveredNotices = await db.Notifications.AsNoTracking().Where(x => x.SourceEntityId == pointId).ToArrayAsync();
        Assert.Equal(2, deliveredNotices.Length);
        foreach (var notice in deliveredNotices)
        {
            using var recipient = factory.CreateClient();
            var email = await db.Users.Where(x => x.Id == notice.RecipientUserId).Select(x => x.Email).SingleAsync();
            using var loggedIn = await recipient.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" });
            var access = await Body(loggedIn, HttpStatusCode.OK);
            recipient.DefaultRequestHeaders.Authorization = new("Bearer", access.GetProperty("accessToken").GetString());
            using var notificationRead = await recipient.GetAsync($"/api/v1/notifications/{notice.Id}");
            await Body(notificationRead, HttpStatusCode.OK);
        }
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private async Task<HttpClient> Login(AuthenticationWebApplicationFactory factory, Guid id)
    {
        await using var db = sql.CreateDbContext();
        var email = await db.Users.Where(x => x.Id == id).Select(x => x.Email).SingleAsync();
        return await WebCookieTestClient.Login(factory, email!);
    }
    private static string Quote(string version) => "\"" + version + "\"";
    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, object input, string? etag = null, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        if (etag is not null) request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(etag));
        return await client.SendAsync(request);
    }
    private static async Task<JsonElement> Body(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}; code=" +
            (response.StatusCode == expected ? "" : JsonDocument.Parse(body).RootElement.TryGetProperty("code", out var code) ? code.GetString() : "unavailable"));
        return JsonSerializer.Deserialize<JsonElement>(body);
    }
    private static object UploadBody(Guid project, Guid point, string purpose, byte[] bytes) => new
    {
        projectId = project,
        targetId = point,
        purpose,
        fileName = "point.jpg",
        mediaType = "image/jpeg",
        sizeBytes = bytes.Length,
        checksumSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
    };
    private static async Task<FieldPointPhotoInput> Upload(AuthenticationWebApplicationFactory factory, HttpClient crew,
        Guid project, Guid point, string purpose, byte marker)
    {
        byte[] bytes = [255, 216, 255, marker, 255, 217];
        var storagePurpose = purpose switch { "BEFORE" => FieldDiscovery.PhotoPurpose, "MEASUREMENT" => FieldDiscovery.MeasurementPhotoPurpose, _ => FieldDiscovery.AfterPhotoPurpose };
        using var created = await Post(crew, "/api/v1/uploads", UploadBody(project, point, storagePurpose, bytes));
        var upload = await Body(created, HttpStatusCode.Created); var uploadId = upload.GetProperty("id").GetGuid();
        using var urls = await Post(crew, $"/api/v1/uploads/{uploadId}/part-urls", new { partNumbers = new[] { 1 } });
        var part = (await Body(urls, HttpStatusCode.OK)).GetProperty("parts")[0].GetProperty("url").GetString();
        using var storageClient = new HttpClient(); using var payload = new ByteArrayContent(bytes);
        payload.Headers.ContentType = new("image/jpeg");
        using var sent = await storageClient.PutAsync(part, payload);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode); Assert.NotNull(sent.Headers.ETag);
        using var session = await crew.GetAsync($"/api/v1/uploads/{uploadId}");
        using var completed = await Post(crew, $"/api/v1/uploads/{uploadId}/complete", new
        {
            checksumSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            parts = new[] { new { partNumber = 1, eTag = sent.Headers.ETag!.Tag } }
        }, session.Headers.ETag!.Tag);
        await Body(completed, HttpStatusCode.Accepted);
        await using (var service = factory.Services.CreateAsyncScope())
            await service.ServiceProvider.GetRequiredService<IUploadService>().ProcessOneVerificationAsync();
        using var verified = await crew.GetAsync($"/api/v1/uploads/{uploadId}");
        var result = await Body(verified, HttpStatusCode.OK);
        Assert.Equal("VERIFIED", result.GetProperty("status").GetString());
        return new(upload.GetProperty("fileId").GetGuid(), Guid.NewGuid(), purpose,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), result.GetProperty("version").GetString()!, DateTimeOffset.UtcNow);
    }

    private static async Task FinishPreviousRepair(RoadGuardDbContext db, GenuineProtectedSource.Source source, ND01OriginalWindowFixture.State old)
    {
        var receipts = new IdempotencyOperationService(db); var repairs = new RepairWorkflowRepository(db, receipts, TimeProvider.System);
        var field = new FieldInspectionWorkflowRepository(db, receipts, TimeProvider.System);
        async Task<string> ItemVersion() => Convert.ToBase64String(await db.RepairItems.Where(x => x.Id == old.Item).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        async Task<bool> Guard(CancellationToken token) => await new ProjectScopeGuard(new ProjectMembershipReadModel(db), TimeProvider.System).AuthorizeAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, token) is not null;
        var start = await repairs.StartExecutionAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, old.Package, old.Item, old.First.TaskId,
            new(Guid.NewGuid(), old.First.Id, DateTimeOffset.UtcNow, old.Operation.Repair!.Start!.AssessmentId), Guid.NewGuid().ToString(), await ItemVersion()), default);
        Assert.Equal(201, start.Status);
        var startId = await db.Set<RepairExecutionStart>().Where(x => x.ItemId == old.Item).Select(x => x.Id).SingleAsync();
        var finish = await repairs.FinishExecutionAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, old.Package, old.Item, old.First.TaskId,
            new(Guid.NewGuid(), startId, DateTimeOffset.UtcNow), Guid.NewGuid().ToString(), start.Version!), default);
        Assert.Equal(201, finish.Status);
        var now = DateTimeOffset.UtcNow; var file = StoredFile.Create(Guid.NewGuid(), "owned/legacy/" + Guid.NewGuid(), "legacy.jpg", "image/jpeg", 4, new string('e', 64), source.Crew, now, null);
        var upload = UploadSession.Create(Guid.NewGuid(), file.Id, source.Crew, file.StorageUri, "AFTER", "image/jpeg", 4, file.Checksum, 8388608, now.AddHours(1));
        upload.StartUploading("fixture", now); db.AddRange(file, upload, FileScope.Create(Guid.NewGuid(), file.Id, source.Project, old.First.TaskId, source.Crew, "AFTER", now)); await db.SaveChangesAsync();
        upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now); await db.SaveChangesAsync(); upload.MarkVerified(); await db.SaveChangesAsync();
        var taskVersion = Convert.ToBase64String(await db.FieldInspectionTasks.Where(x => x.Id == old.First.TaskId).Select(x => x.RowVersion).SingleAsync());
        var submitted = await field.ExecuteAsync(new(source.Project, old.First.TaskId, "submit", new FieldSubmissionInputFact(Guid.NewGuid(), old.First.Id, null,
            [new("depth", "DepressionDepth", 0, "KNOWN", null, "LENGTH", "mm", null, null, "road", "gauge", "depth")],
            [new(Guid.NewGuid(), file.Id, "AFTER", file.Checksum, file.MimeType, now, "POST_REPAIR_CAPTURE")],
            new("POSITION_CHECKLIST", "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", null, null, ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1), "REPAIR_CLAIM", true, null),
            Guid.NewGuid().ToString(), taskVersion, new(source.Crew, UserRoleCode.RepairCrew, source.Crew, "DIRECT", true)), Guard, default);
        Assert.Equal(201, submitted.Status);
        var intake = await db.Set<FieldInspectionSubmission>().AsNoTracking().SingleAsync(x => x.TaskId == old.First.TaskId);
        var finishId = await db.Set<RepairExecutionFinish>().Where(x => x.ItemId == old.Item).Select(x => x.Id).SingleAsync();
        var attempt = await repairs.SubmitAttemptAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, old.Package, old.Item, old.First.TaskId,
            new(intake.Id, intake.ContentHash, finishId), Guid.NewGuid().ToString(), await ItemVersion()), default); Assert.Equal(201, attempt.Status);
        var review = await repairs.ReviewAttemptAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, old.Package, old.Item, old.First.TaskId,
            new(intake.Id, "ACCEPT", "Legacy verified history"), Guid.NewGuid().ToString(), attempt.Version!), default); Assert.Equal(201, review.Status);
        var final = await repairs.ConfirmFinalAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, old.Package, old.Item,
            new("Legacy final, not a point bypass"), Guid.NewGuid().ToString(), review.Version!), default); Assert.Equal(201, final.Status);
    }
}
