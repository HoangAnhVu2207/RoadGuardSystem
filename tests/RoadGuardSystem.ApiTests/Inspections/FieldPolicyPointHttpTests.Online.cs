using RoadGuardSystem.Repositories;
using Microsoft.EntityFrameworkCore.Infrastructure;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.TestFixtures;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class FieldPolicyPointHttpTests
{
    [Fact]
    public async Task PolicyMeasurementIntentIsPersistedAndConditionalAssignmentRequiresPublishedPolicy()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        using var pm = await Login(factory, source.Pm);
        factory.Services.GetRequiredService<IConfiguration>()["Features:FieldPointPolicyAuthorityEnabled"] = "true";
        var defect = await db.Defects.AsNoTracking().SingleAsync(x => x.Id == source.Defect);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect)
            .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var path = $"/api/v1/projects/{source.Project}/field-inspection-tasks";
        object Request(string mode) => new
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
            dueAt = DateTimeOffset.UtcNow.AddDays(1),
            measurementExecutionMode = mode
        };
        using var denied = await Post(pm, path, Request(FieldPolicyPointRules.ConditionalRepair));
        Assert.Equal("published_policy_set_required", (await Body(denied, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        Assert.False(await db.FieldInspectionTasks.AnyAsync(x => x.ProjectId == source.Project));
        using var created = await Post(pm, path, Request(FieldPolicyPointRules.MeasureOnly));
        var task = (await Body(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var read = await pm.GetAsync(path + "/" + task);
        var detail = await Body(read, HttpStatusCode.OK);
        Assert.Equal("MEASURE_ONLY", detail.GetProperty("measurementExecutionMode").GetString());
        Assert.False(detail.TryGetProperty("policySetRevisionId", out _));
        var intent = await db.Set<FieldPolicyTaskIntent>().AsNoTracking().SingleAsync(x => x.TaskId == task);
        Assert.Equal(FieldPolicyPointRules.MeasureOnly, intent.Mode);
        Assert.Equal(source.Project, intent.ProjectId);
        Assert.Null(intent.PolicySetId);
        Assert.Single(await db.FieldInspectionTasks.Where(x => x.ProjectId == source.Project).ToArrayAsync());
        Assert.Single(await db.Defects.Where(x => x.ProjectId == source.Project).ToArrayAsync());
    }

    [Fact]
    public async Task PolicySetListEnforcesProjectRoleStatusSearchAndPageBoundaries()
    {
        var clock = new PointClock();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services => services.AddSingleton<TimeProvider>(clock));
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        using var old = (await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect))).Keys;
        using var pm = await Login(factory, source.Pm);
        using var sup = await Login(factory, source.Supervisor);
        using var crew = await Login(factory, source.Crew);
        var path = $"/api/v1/projects/{source.Project}/field-policy-sets";
        using var disabled = await pm.GetAsync(path);
        Assert.Equal("feature_disabled", (await Body(disabled, HttpStatusCode.NotFound)).GetProperty("code").GetString());
        factory.Services.GetRequiredService<IConfiguration>()["Features:FieldPointPolicyAuthorityEnabled"] = "true";
        using var denied = await crew.GetAsync(path);
        await Body(denied, HttpStatusCode.Forbidden);
        using var outside = await pm.GetAsync($"/api/v1/projects/{Guid.NewGuid()}/field-policy-sets");
        await Body(outside, HttpStatusCode.Forbidden);
        foreach (var query in new[] { "?limit=0", "?limit=101", "?state=OTHER", "?afterId=" + Guid.Empty, "?search=" + new string('x', 201) })
        {
            using var invalid = await pm.GetAsync(path + query);
            await Body(invalid, HttpStatusCode.BadRequest);
        }
        var revision = await db.Set<RepairPolicyRevision>().SingleAsync(x => x.ProjectId == source.Project);
        var segment = await db.RoadSegments.SingleAsync(x => x.SegmentSetId == source.Set);
        var now = DateTimeOffset.UtcNow;
        clock.Advanced = now;
        async Task<Guid> Publish(string name, int from, int to)
        {
            var id = Guid.NewGuid();
            using var created = await Post(pm, path, new
            {
                originId = id,
                name,
                rules = new[] { new FieldPolicySetRule(revision.Id, source.Route, segment.Id, 1.2m, 1.6m, .2m, .6m) },
                effectiveFrom = now.AddMinutes(from),
                effectiveTo = now.AddMinutes(to)
            });
            await Body(created, HttpStatusCode.Created);
            return id;
        }
        var live = await Publish("Active Road", 0, 60);
        var future = await Publish("Scheduled Road", 10, 60);
        var expired = await Publish("Past Road", -1, 1);
        var revoked = await Publish("Withdrawn Road", -1, 1);
        using var detail = await pm.GetAsync(path + "/" + revoked);
        using var revoke = await Post(pm, path + "/" + revoked + "/revocations", new { reason = "Test withdrawal" }, detail.Headers.ETag!.Tag);
        await Body(revoke, HttpStatusCode.Created);
        clock.Advanced = now.AddMinutes(1);
        foreach (var (state, expected) in new[] { ("ACTIVE", live), ("SCHEDULED", future), ("EXPIRED", expired), ("REVOKED", revoked) })
        {
            using var response = await sup.GetAsync(path + "?state=" + state + "&search=Road");
            Assert.True(response.Headers.CacheControl!.NoStore);
            var row = Assert.Single((await Body(response, HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
            Assert.Equal(expected, row.GetProperty("id").GetGuid());
            Assert.Equal(source.Project, row.GetProperty("projectId").GetGuid());
            Assert.Equal(revision.Id, Assert.Single(row.GetProperty("rules").EnumerateArray()).GetProperty("policyRevisionId").GetGuid());
            Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("version").GetString()));
        }
        using var empty = await pm.GetAsync(path + "?search=missing");
        Assert.Empty((await Body(empty, HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
        using var first = await pm.GetAsync(path + "?limit=2");
        var page = await Body(first, HttpStatusCode.OK);
        var marker = page.GetProperty("nextAfterId").GetGuid();
        Assert.Equal(marker, page.GetProperty("items")[1].GetProperty("id").GetGuid());
        using var next = await pm.GetAsync(path + "?limit=2&afterId=" + marker);
        var last = await Body(next, HttpStatusCode.OK);
        Assert.False(last.TryGetProperty("nextAfterId", out var end) && end.ValueKind != JsonValueKind.Null);
        var ids = page.GetProperty("items").EnumerateArray().Concat(last.GetProperty("items").EnumerateArray())
            .Select(x => x.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal(4, ids.Length);
        Assert.True(ids.ToHashSet().SetEquals([live, future, expired, revoked]));
    }

    [Theory]
    [InlineData("assigned")]
    [InlineData("discovered")]
    [InlineData("over-threshold")]
    [InlineData("measure-only")]
    [InlineData("revoked")]
    [InlineData("stale-version")]
    [InlineData("cross-point-photo")]
    [InlineData("coverage-missing")]
    [InlineData("coverage-partial")]
    [InlineData("measure-only-coverage-missing")]
    [InlineData("legacy-assessment-coverage")]
    [InlineData("conditional-batch")]
    public async Task PolicyPointsUseActualSubjectsAndRealPrivateUploadsWithoutManualGrants(string condition)
    {
        await using var storage = await OwnedWebMinio.StartAsync(createBucket: true);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services => storage.Configure(services), allowExternalStorage: true);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        using var pm = await Login(factory, source.Pm); using var crew = await Login(factory, source.Crew);
        using var sup = await Login(factory, source.Supervisor);
        factory.Services.GetRequiredService<IConfiguration>()["Features:FieldPointPolicyAuthorityEnabled"] = "true";
        var prefix = $"/api/v1/projects/{source.Project}";
        var legacyCoverage = condition == "legacy-assessment-coverage";
        var withoutCoverage = condition is "coverage-missing" or "measure-only-coverage-missing" || legacyCoverage;
        var measureOnly = condition is "measure-only" or "measure-only-coverage-missing";
        if (withoutCoverage)
        {
            var defectTypeCode = await db.Defects.Where(x => x.Id == source.Defect)
                .Select(x => x.DefectTypeCode).SingleAsync();
            var policies = prefix + "/repair-policies/drafts";
            using var draft = await Post(pm, policies, new RepairPolicyDefinitionInput(defectTypeCode, "nd01-checklist",
                [new("DepressionDepth", "mm", 0, 3)], ["DANGER"], "Publish policy independently of road coverage"));
            var draftId = (await Body(draft, HttpStatusCode.Created)).GetProperty("id").GetGuid();
            using var publishedPolicy = await Post(pm, policies + $"/{draftId}/publish",
                new RepairPolicyReasonInput("Accept test policy"), draft.Headers.ETag!.Tag);
            await Body(publishedPolicy, HttpStatusCode.Created);
        }
        else
        {
            var old = await ND01OriginalWindowFixture.Prepare(db,
                new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
            using var keys = old.Keys;
            await FinishPreviousRepair(db, source, old);
            // New accepted damage may reuse road coverage without reopening the completed original Defect.
            var actualSubject = await AddPolicyBatchDefect(source);
            source = source with { Defect = actualSubject.Id };
        }
        var coverageMappings = db.Set<RoadCoverageMapping>().AsNoTracking().Where(x => x.ProjectId == source.Project);
        if (withoutCoverage) Assert.Equal(0, await coverageMappings.CountAsync());
        if (condition == "coverage-partial")
        {
            var mapping = await coverageMappings.SingleAsync();
            Assert.Equal(1m, mapping.From);
            Assert.Equal(2m, mapping.To);
        }
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().SingleAsync(x => x.ProjectId == source.Project);
        var segment = await db.RoadSegments.AsNoTracking().SingleAsync(x => x.SegmentSetId == source.Set);
        var fromMeters = condition == "coverage-partial" ? 1.8m : 1.2m;
        var toMeters = fromMeters + .4m;
        var setId = Guid.NewGuid();
        using var published = await Post(pm, prefix + "/field-policy-sets", new
        {
            originId = setId,
            name = "Owned conditional repair policy set",
            rules = new[] { new FieldPolicySetRule(policy.Id, source.Route, segment.Id, fromMeters, condition == "over-threshold" ? 2m : toMeters, .2m, .6m) },
            effectiveFrom = DateTimeOffset.UtcNow.AddMinutes(-1),
            effectiveTo = DateTimeOffset.UtcNow.AddHours(3)
        });
        await Body(published, HttpStatusCode.Created);
        var defect = await db.Defects.AsNoTracking().SingleAsync(x => x.Id == source.Defect);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect)
            .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var measuredScope = new
        {
            physicalRoadId = source.Road,
            routeVersionId = source.Route,
            segmentSetId = source.Set,
            segmentId = segment.Id,
            fromMeters,
            toMeters,
            offsetFromMeters = .2m,
            offsetToMeters = .6m
        };
        Guid task;
        Guid? untouchedTask = null;
        if (condition == "conditional-batch")
        {
            factory.Services.GetRequiredService<IConfiguration>()["Features:DefectGroupsEnabled"] = "true";
            var second = await AddPolicyBatchDefect(source);
            var members = new[] { new { defectId = source.Defect, defectVersion }, new { defectId = second.Id, defectVersion = second.Version } };
            using var group = await Post(pm, prefix + "/defect-groups", new { displayName = "Independent policy tasks", defects = members });
            var groupId = (await Body(group, HttpStatusCode.Created)).GetProperty("id").GetGuid();
            using var dispatched = await Post(pm, prefix + $"/defect-groups/{groupId}/measurement-batches", new
            {
                assignedToUserId = source.Crew,
                dueAt = DateTimeOffset.UtcNow.AddHours(2),
                measurementExecutionMode = FieldPolicyPointRules.ConditionalRepair,
                policySetRevisionId = setId,
                items = members.Select(x => new
                {
                    x.defectId,
                    x.defectVersion,
                    sourceKind = "REPORTER",
                    routeVersionId = source.Route,
                    segmentSetId = source.Set,
                    purpose = "PRE_MEASUREMENT",
                    requiredMeasurementType = 1,
                    measurementScope = JsonSerializer.Serialize(measuredScope, Json)
                }).ToArray()
            }, group.Headers.ETag!.Tag);
            var items = (await Body(dispatched, HttpStatusCode.Created)).GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(2, items.Length);
            Assert.All(items, x => Assert.Equal(setId, x.GetProperty("policySetRevisionId").GetGuid()));
            task = items.Single(x => x.GetProperty("defectId").GetGuid() == source.Defect).GetProperty("fieldTaskId").GetGuid();
            untouchedTask = items.Single(x => x.GetProperty("defectId").GetGuid() == second.Id).GetProperty("fieldTaskId").GetGuid();
        }
        else
        {
            using var created = await Post(pm, prefix + "/field-inspection-tasks", new
            {
                defectId = source.Defect,
                defectVersion,
                sourceKind = "REPORTER",
                routeVersionId = source.Route,
                segmentSetId = source.Set,
                purpose = "PRE_MEASUREMENT",
                requiredMeasurementType = 1,
                measurementScope = JsonSerializer.Serialize(measuredScope, Json),
                assignedToUserId = source.Crew,
                dueAt = DateTimeOffset.UtcNow.AddHours(2),
                measurementExecutionMode = measureOnly ? FieldPolicyPointRules.MeasureOnly : FieldPolicyPointRules.ConditionalRepair,
                policySetRevisionId = measureOnly ? (Guid?)null : setId
            });
            task = (await Body(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        }
        var parent = prefix + $"/field-inspection-tasks/{task}";
        using var taskBeforeAccept = await crew.GetAsync(parent);
        await Body(taskBeforeAccept, HttpStatusCode.OK);
        using var accepted = await Post(crew, parent + "/accept", new { reason = "Owned policy test" }, taskBeforeAccept.Headers.ETag!.Tag);
        await Body(accepted, HttpStatusCode.Created);
        using var startedParent = await Post(crew, parent + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow },
            accepted.Headers.ETag!.Tag);
        await Body(startedParent, HttpStatusCode.Created);
        var assignment = await db.FieldInspectionAssignments.AsNoTracking().SingleAsync(x =>
            x.FieldInspectionTaskId == task && x.Status == FieldInspectionAssignmentStatus.Active);
        var point = Guid.NewGuid(); var path = prefix + $"/field-repair-points/{point}";
        var subjectKind = condition == "discovered" ? FieldPolicyPointRules.DiscoveredSource : FieldPolicyPointRules.AssignedDefect;
        using var parentRead = await crew.GetAsync(parent);
        await Body(parentRead, HttpStatusCode.OK);
        using var record = await Post(crew, parent + "/repair-points", new
        { clientObservationId = point, assignmentId = assignment.Id, flowVersion = 3, subjectKind }, parentRead.Headers.ETag!.Tag);
        var pointBody = await Body(record, HttpStatusCode.Created);
        Assert.Equal(3, pointBody.GetProperty("flowVersion").GetInt32());
        Assert.Equal(measureOnly ? FieldPolicyPointRules.MeasureOnly : FieldPolicyPointRules.ConditionalRepair,
            pointBody.GetProperty("assignmentMode").GetString());
        if (measureOnly)
        {
            Assert.True(pointBody.TryGetProperty("policy", out var absentPolicy));
            Assert.Equal(JsonValueKind.Null, absentPolicy.ValueKind);
            Assert.True(pointBody.TryGetProperty("policySetRevisionId", out var absentPolicyId));
            Assert.Equal(JsonValueKind.Null, absentPolicyId.ValueKind);
        }
        else
        {
            Assert.Equal(setId, pointBody.GetProperty("policySetRevisionId").GetGuid());
            var schema = pointBody.GetProperty("policy");
            Assert.Equal(setId, schema.GetProperty("policySetRevisionId").GetGuid());
            Assert.Equal(policy.DefectTypeCode, schema.GetProperty("defectTypeCode").GetString());
            Assert.Equal(policy.ChecklistVersion, schema.GetProperty("checklistVersion").GetString());
            var measurement = Assert.Single(schema.GetProperty("measurements").EnumerateArray());
            Assert.Equal("DepressionDepth", measurement.GetProperty("code").GetString());
            Assert.Equal("mm", measurement.GetProperty("unit").GetString());
            Assert.Equal(0, measurement.GetProperty("minimum").GetDecimal());
            Assert.Equal(3, measurement.GetProperty("maximum").GetDecimal());
            Assert.Equal("DANGER", Assert.Single(schema.GetProperty("stopConditions").EnumerateArray()).GetString());
        }
        Assert.Equal(condition == "discovered", await db.Set<FieldDiscovery>().AnyAsync(x => x.Id == point));
        using var collision = await Post(crew, parent + "/repair-points",
            new { clientObservationId = point, assignmentId = assignment.Id }, parentRead.Headers.ETag!.Tag);
        await Body(collision, HttpStatusCode.Conflict);
        Assert.False(await db.Set<FieldRepairPoint>().AnyAsync(x => x.Id == point));
        var photos = new List<FieldPointPhotoInput>();
        for (var i = 0; i < 3; i++)
        {
            photos.Add(await Upload(factory, crew, source.Project, point, "BEFORE", (byte)(110 + i)));
            photos.Add(await Upload(factory, crew, source.Project, point, "MEASUREMENT", (byte)(120 + i)));
        }
        var scope = new RepairActualScopeData(source.Road, source.Route, source.Set, null, null, fromMeters, toMeters, .2m, .6m);
        var facts = new FieldPolicyAssessmentFacts(defect.DefectTypeCode, DefectSeverity.Low, DateTimeOffset.UtcNow,
            new("POSITION_CHECKLIST", "SEGMENT_MARKINGS_CONFIRMED", null, null, ObservedSegmentId: segment.Id,
                ObservedRouteVersionId: source.Route, ObservedChainageMeters: (double)(fromMeters + .2m)), scope,
            [new("depth", "DepressionDepth", condition == "over-threshold" ? 1000 : 1, "KNOWN", null, "LENGTH", "mm",
                null, null, "on road", "depth gauge", "measurement", "FIELD")],
            new() { ["DANGER"] = false }, policy.ChecklistVersion);
        if (condition == "discovered")
        {
            var sourceInput = new FieldDiscoverySubmitInput(Guid.NewGuid(), null, "Real discovered source", facts.DefectTypeCode,
                facts.Severity, facts.ObservedAt, facts.LocationProof, facts.Scope, facts.Measurements, facts.StopConditions,
                photos.Where(x => x.Purpose == "BEFORE").Select(x => new FieldDiscoveryPhotoInput(x.FileId, x.ChecksumSha256, null, null, x.CapturedAt)).ToArray(),
                facts.ChecklistVersion);
            using var sourceRead = await crew.GetAsync(path);
            var sourceVersion = (await Body(sourceRead, HttpStatusCode.OK)).GetProperty("sourceVersion").GetString();
            using var submittedSource = await Post(crew, path + "/source-submissions", sourceInput, "\"" + sourceVersion + "\"");
            await Body(submittedSource, HttpStatusCode.Created);
        }
        using var before = await crew.GetAsync(path);
        await Body(before, HttpStatusCode.OK);
        if (condition == "cross-point-photo")
        {
            var otherId = Guid.NewGuid();
            using var other = await Post(crew, parent + "/repair-points", new
            {
                clientObservationId = otherId,
                assignmentId = assignment.Id,
                flowVersion = 3,
                subjectKind = FieldPolicyPointRules.DiscoveredSource
            }, parentRead.Headers.ETag!.Tag);
            await Body(other, HttpStatusCode.Created);
            var otherPhoto = await Upload(factory, crew, source.Project, otherId, "MEASUREMENT", 222);
            photos[3] = otherPhoto;
        }
        using var assessed = await Post(crew, path + "/assessments",
            new FieldPointAssessmentRequest(Guid.NewGuid(), null, photos.ToArray(), facts), before.Headers.ETag!.Tag);
        if (condition == "cross-point-photo")
        {
            Assert.Equal("evidence_scope_mismatch", (await Body(assessed, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            Assert.False(await db.Set<FieldPolicyPointEntry>().AnyAsync(x => x.PointId == point));
            return;
        }
        var assessment = await Body(assessed, HttpStatusCode.Created);
        var assessmentId = assessment.GetProperty("entryId").GetGuid();
        if (condition == "revoked")
        {
            using var revocation = await Post(pm, prefix + $"/field-policy-sets/{setId}/revocations",
                new FieldPolicySetRevokeInput("Actual PM emergency policy revocation"), published.Headers.ETag!.Tag);
            await Body(revocation, HttpStatusCode.Created);
            using var denied = await Post(crew, path + "/starts", new FieldPointExecutionInput(Guid.NewGuid(), assessmentId),
                assessed.Headers.ETag!.Tag);
            await Body(denied, HttpStatusCode.Conflict);
            Assert.Null((await db.Set<FieldPolicyPointExecution>().AsNoTracking().SingleAsync(x => x.Id == point)).StartOriginId);
            return;
        }
        if (condition == "stale-version")
        {
            using var denied = await Post(crew, path + "/starts", new FieldPointExecutionInput(Guid.NewGuid(), assessmentId), before.Headers.ETag!.Tag);
            Assert.Equal("concurrency_conflict", (await Body(denied, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            Assert.False(await db.Set<FieldPolicyPointEntry>().AnyAsync(x => x.PointId == point && x.Kind == "START"));
            return;
        }
        if (condition == "over-threshold" || measureOnly)
        {
            using var deniedStart = await Post(crew, path + "/starts",
                new FieldPointExecutionInput(Guid.NewGuid(), assessmentId), assessed.Headers.ETag!.Tag);
            await Body(deniedStart, HttpStatusCode.Conflict);
            var subject = assessment.GetProperty("point").GetProperty("subjectVersion").Deserialize<FieldPolicySubjectVersion>(Json)!;
            using var referred = await Post(crew, path + "/normal-referrals",
                new FieldPolicyNormalReferralInput(Guid.NewGuid(), assessmentId, subject), assessed.Headers.ETag!.Tag);
            var referral = await Body(referred, HttpStatusCode.Created);
            var measuredId = referral.GetProperty("entryId").GetGuid();
            var queue = prefix + $"/field-repair-points?flowVersion=3&state=NORMAL_REFERRED&parentTaskId={task}&limit=1";
            using var pending = await pm.GetAsync(queue);
            var pendingItem = Assert.Single((await Body(pending, HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
            Assert.Equal(point, pendingItem.GetProperty("id").GetGuid());
            Assert.Equal("PENDING_REVIEW", pendingItem.GetProperty("normalReferral").GetProperty("state").GetString());
            using var restricted = await sup.GetAsync(queue);
            Assert.Empty((await Body(restricted, HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
            using var replacePending = await Post(crew, path + "/assessments",
                new FieldPointAssessmentRequest(Guid.NewGuid(), null, photos.ToArray(), facts), referred.Headers.ETag!.Tag);
            Assert.Equal("point_measurement_sealed", (await Body(replacePending, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var confirmed = await Post(pm, path + "/measurement-reviews",
                new FieldPolicyMeasurementReviewInput(Guid.NewGuid(), measuredId, "CONFIRM", subject,
                    "Actual PM measurement acceptance without fake FIELD completion"), referred.Headers.ETag!.Tag);
            await Body(confirmed, HttpStatusCode.Created);
            Assert.Equal("ACCEPTED", (await db.Set<FieldPolicyNormalReferral>().AsNoTracking().SingleAsync(x => x.Id == measuredId)).State);
            if (withoutCoverage)
            {
                Assert.False(await db.Set<FieldPolicyPointEntry>().AnyAsync(x => x.PointId == point && x.Kind == "START"));
                Assert.Equal(0, await coverageMappings.CountAsync());
                Assert.DoesNotContain(assessment.GetProperty("reasonCodes").EnumerateArray(),
                    x => x.GetString() == "FIELD_COVERAGE_UNVERIFIED");
                return;
            }
            Assert.False(await db.FieldInspectionReviews.AnyAsync(x => x.TaskId == task));
            Assert.False(await db.Set<FieldDiscoveryGrant>().AnyAsync(x => x.ParentTaskId == task));
            using var overwrite = await Post(crew, path + "/assessments",
                new FieldPointAssessmentRequest(Guid.NewGuid(), null, photos.ToArray(), facts), confirmed.Headers.ETag!.Tag);
            Assert.Equal("point_measurement_sealed", (await Body(overwrite, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var refreshed = await pm.GetAsync(queue);
            var acceptedView = Assert.Single((await Body(refreshed, HttpStatusCode.OK)).GetProperty("items").EnumerateArray())
                .GetProperty("normalReferral");
            Assert.True(acceptedView.GetProperty("measurementAccepted").GetBoolean());
            var acceptedMeasurement = await db.Set<FieldPolicyNormalReferral>().AsNoTracking().SingleAsync(x => x.Id == measuredId);
            Assert.Equal(Convert.ToBase64String(acceptedMeasurement.RowVersion), acceptedView.GetProperty("version").GetString());
            Assert.Equal(acceptedMeasurement.ContentHash, acceptedView.GetProperty("contentHash").GetString());
            var reference = new PointMeasuredSource("POINT_MEASUREMENT", measuredId,
                Convert.ToBase64String(acceptedMeasurement.RowVersion), acceptedMeasurement.ContentHash);
            var currentDefectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect)
                .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
            using var packageCreated = await Post(pm, prefix + "/repair-packages", new
            {
                defectId = source.Defect,
                defectVersion = currentDefectVersion,
                obligations = new[] { new { kind = "FORMAL_REPAIR", mandatory = true, scope, reason = "Actual measured remainder" } },
                reason = "Native NORMAL source reuse"
            }, Quote(currentDefectVersion));
            var packageId = (await Body(packageCreated, HttpStatusCode.Created)).GetProperty("id").GetGuid();
            var obligation = await db.RepairObligations.AsNoTracking().SingleAsync(x => EF.Property<Guid>(x, "PackageId") == packageId);
            using var proposed = await Post(pm, prefix + $"/repair-packages/{packageId}/items", new
            {
                obligationId = obligation.Id,
                mode = "NORMAL",
                repairPlan = "Approved native repair using accepted source",
                checklistVersion = policy.ChecklistVersion,
                reason = "Reuse original measured facts",
                measuredSource = reference
            }, packageCreated.Headers.ETag!.Tag);
            var itemId = (await Body(proposed, HttpStatusCode.Created)).GetProperty("id").GetGuid();
            Assert.True(await db.Set<FieldPolicyNormalPlanSource>().AnyAsync(x => x.ItemId == itemId && x.MeasuredSourceId == measuredId));
            using var approved = await Post(sup, prefix + $"/repair-packages/{packageId}/items/{itemId}/approve",
                new { reason = "SUP inspects measured source and NORMAL plan" }, proposed.Headers.ETag!.Tag);
            await Body(approved, HttpStatusCode.Created);
            using var contextCreated = await Post(sup, prefix + $"/repair-packages/{packageId}/items/{itemId}/grouping-contexts",
                new NormalGroupingContextInput(null, Guid.Empty, "", "MAIN", "PATCH", false, "Actual accepted point source", reference),
                approved.Headers.ETag!.Tag);
            await Body(contextCreated, HttpStatusCode.Created);
            var declaredContext = await db.Set<NormalGroupingContext>().AsNoTracking().SingleAsync(x => x.ItemId == itemId);
            Assert.Null(declaredContext.SourceSubmissionId);
            Assert.Equal(measuredId, declaredContext.MeasuredSourceId);
            using var assignedNormal = await Post(pm, prefix + $"/repair-packages/{packageId}/items/{itemId}/assign", new
            {
                task = new
                {
                    defectId = source.Defect,
                    defectVersion = currentDefectVersion,
                    sourceKind = "REPORTER",
                    routeVersionId = source.Route,
                    segmentSetId = source.Set,
                    purpose = "POST_REPAIR",
                    requiredMeasurementType = 1,
                    measurementScope = "{}",
                    assignedToUserId = source.Crew,
                    dueAt = DateTimeOffset.UtcNow.AddHours(2)
                },
                reason = "Assign approved NORMAL plan with explicit accepted measurement reuse"
            }, approved.Headers.ETag!.Tag);
            var nativeTask = (await Body(assignedNormal, HttpStatusCode.Created)).GetProperty("taskId").GetGuid();
            Assert.Equal(6, await db.Set<FieldInspectionEvidenceReuseDecision>().CountAsync(x => x.TaskId == nativeTask && x.SourceKind == "POINT_MEASUREMENT"));
            var nativePath = prefix + $"/field-inspection-tasks/{nativeTask}";
            using var nativeRead = await crew.GetAsync(nativePath); await Body(nativeRead, HttpStatusCode.OK);
            using var nativeAccepted = await Post(crew, nativePath + "/accept", new { reason = "Accept native NORMAL work" }, nativeRead.Headers.ETag!.Tag);
            await Body(nativeAccepted, HttpStatusCode.Created);
            using var nativeBeforeStart = await crew.GetAsync(nativePath); await Body(nativeBeforeStart, HttpStatusCode.OK);
            using var nativeStarted = await Post(crew, nativePath + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, nativeBeforeStart.Headers.ETag!.Tag);
            await Body(nativeStarted, HttpStatusCode.Created);
            var firstNative = await db.Set<FieldTaskStartOrigin>().AsNoTracking().SingleAsync(x => x.TaskId == nativeTask);
            var itemVersion = Convert.ToBase64String(await db.RepairItems.Where(x => x.Id == itemId)
                .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
            using var nativeAssessment = await Post(crew, prefix + $"/repair-packages/{packageId}/items/{itemId}/tasks/{nativeTask}/assessment",
                new RepairMeasurementAssessmentData(Guid.NewGuid(), firstNative.Id, null, null, null, MeasuredSource: reference), Quote(itemVersion));
            var adopted = await Body(nativeAssessment, HttpStatusCode.Created);
            Assert.Equal("READY", adopted.GetProperty("readiness").GetString());
            Assert.Equal(6, await db.Set<RepairMeasurementAssessment>().Where(x => x.Id == adopted.GetProperty("id").GetGuid())
                .SelectMany(x => x.Evidence).CountAsync());
            Assert.False(await db.FieldInspectionSubmissions.AnyAsync(x => x.TaskId == task));
            if (condition == "over-threshold")
            {
                using var nativeCurrent = await crew.GetAsync(nativePath);
                await Body(nativeCurrent, HttpStatusCode.OK);
                var childId = Guid.NewGuid();
                using var prohibited = await Post(crew, nativePath + "/repair-points", new
                {
                    clientObservationId = childId,
                    assignmentId = firstNative.AssignmentId,
                    flowVersion = 3,
                    subjectKind = FieldPolicyPointRules.AssignedDefect
                }, nativeCurrent.Headers.ETag!.Tag);
                Assert.Equal("point_parent_mode_not_supported", (await Body(prohibited, HttpStatusCode.Conflict)).GetProperty("code").GetString());
                using var child = await Post(crew, nativePath + "/repair-points", new
                {
                    clientObservationId = childId,
                    assignmentId = firstNative.AssignmentId,
                    flowVersion = 3,
                    subjectKind = FieldPolicyPointRules.DiscoveredSource
                }, nativeCurrent.Headers.ETag!.Tag);
                var childView = await Body(child, HttpStatusCode.Created);
                Assert.Equal(setId, childView.GetProperty("policySetRevisionId").GetGuid());
                var childPath = prefix + $"/field-repair-points/{childId}";
                var childPhotos = new List<FieldPointPhotoInput>();
                for (var j = 0; j < 3; j++)
                {
                    childPhotos.Add(await Upload(factory, crew, source.Project, childId, "BEFORE", (byte)(165 + j)));
                    childPhotos.Add(await Upload(factory, crew, source.Project, childId, "MEASUREMENT", (byte)(175 + j)));
                }
                var childFacts = facts with
                {
                    ObservedAt = DateTimeOffset.UtcNow,
                    Scope = scope with { FromMeters = 1.7m, ToMeters = 1.9m },
                    LocationProof = facts.LocationProof with { ObservedChainageMeters = 1.8 },
                    Measurements = [facts.Measurements[0] with { Value = 1 }]
                };
                using var publishedChild = await Post(crew, childPath + "/source-submissions",
                    new FieldDiscoverySubmitInput(Guid.NewGuid(), null, "Independent damage during NORMAL", childFacts.DefectTypeCode,
                        childFacts.Severity, childFacts.ObservedAt, childFacts.LocationProof, childFacts.Scope, childFacts.Measurements,
                        childFacts.StopConditions, childPhotos.Where(x => x.Purpose == "BEFORE").Select(x =>
                            new FieldDiscoveryPhotoInput(x.FileId, x.ChecksumSha256, null, null, x.CapturedAt)).ToArray(), childFacts.ChecklistVersion),
                    Quote(childView.GetProperty("sourceVersion").GetString()!));
                await Body(publishedChild, HttpStatusCode.Created);
                using var currentChild = await crew.GetAsync(childPath);
                await Body(currentChild, HttpStatusCode.OK);
                using var childAssessment = await Post(crew, childPath + "/assessments",
                    new FieldPointAssessmentRequest(Guid.NewGuid(), null, childPhotos.ToArray(), childFacts), currentChild.Headers.ETag!.Tag);
                var childAssessmentId = (await Body(childAssessment, HttpStatusCode.Created)).GetProperty("entryId").GetGuid();
                using var childStart = await Post(crew, childPath + "/starts",
                    new FieldPointExecutionInput(Guid.NewGuid(), childAssessmentId), childAssessment.Headers.ETag!.Tag);
                var childResult = (await Body(childStart, HttpStatusCode.Created)).GetProperty("point");
                Assert.Equal(firstNative.Id, childResult.GetProperty("parentStartOriginId").GetGuid());
                Assert.Equal(RepairMode.Normal, (await db.RepairItems.AsNoTracking().SingleAsync(x => x.Id == itemId)).Mode);
            }
            return;
        }
        var startVersion = assessed.Headers.ETag!.Tag;
        FieldPolicyPointEntry? historicalAssessment = null;
        if (legacyCoverage)
        {
            // Seed an immutable pre-upgrade assessment without changing the entry from the current API.
            var current = await db.Set<FieldPolicyPointEntry>().AsNoTracking().SingleAsync(x => x.Id == assessmentId);
            var historicalPayload = JsonNode.Parse(current.PayloadJson)!.AsObject();
            historicalPayload["admissionReasons"] = new JsonArray(JsonValue.Create("FIELD_COVERAGE_UNVERIFIED"));
            var originId = Guid.NewGuid();
            var command = new FieldPointCommand("assess", originId, new FieldPolicyPointAssessmentInput(originId, facts, photos.ToArray()));
            var contentHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { pointId = point, actor = source.Crew, command }, Json))).ToLowerInvariant();
            historicalAssessment = FieldPolicyPointEntry.Create(Guid.NewGuid(), source.Project, point, source.Crew,
                originId, "ASSESSMENT", historicalPayload.ToJsonString(), contentHash, current.RecordedAt);
            db.Add(historicalAssessment);
            await db.SaveChangesAsync();
            var execution = await db.Set<FieldPolicyPointExecution>().SingleAsync(x => x.Id == point);
            assessmentId = historicalAssessment.Id;
            execution.Assess(assessmentId);
            await db.SaveChangesAsync();
            startVersion = Quote(Convert.ToBase64String(execution.RowVersion));
        }
        var startInput = new FieldPointExecutionInput(Guid.NewGuid(), assessmentId);
        crew.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var noCsrf = await Post(crew, path + "/starts", startInput, startVersion);
        await Body(noCsrf, HttpStatusCode.Forbidden);
        await WebCookieTestClient.RefreshCsrf(crew);
        var startKey = Guid.NewGuid().ToString();
        var startResponses = await Task.WhenAll(Post(crew, path + "/starts", startInput, startVersion, startKey),
            Post(crew, path + "/starts", startInput, startVersion, startKey));
        using var started = startResponses[0]; using var repeatedStart = startResponses[1];
        var start = await Body(started, HttpStatusCode.Created);
        var replayedStart = await Body(repeatedStart, HttpStatusCode.Created);
        Assert.DoesNotContain(assessment.GetProperty("reasonCodes").EnumerateArray(),
            x => x.GetString() == "FIELD_COVERAGE_UNVERIFIED");
        Assert.DoesNotContain(start.GetProperty("reasonCodes").EnumerateArray(),
            x => x.GetString() == "FIELD_COVERAGE_UNVERIFIED");
        Assert.Equal(start.GetProperty("entryId").GetGuid(), replayedStart.GetProperty("entryId").GetGuid());
        Assert.Single(await db.Set<FieldPolicyPointEntry>().Where(x => x.PointId == point && x.Kind == "START").ToArrayAsync());
        Assert.Equal("IN_PROGRESS", start.GetProperty("point").GetProperty("state").GetString());
        if (untouchedTask is Guid otherTask)
        {
            Assert.False(await db.Set<FieldTaskStartOrigin>().AnyAsync(x => x.TaskId == otherTask));
            Assert.False(await db.Set<FieldPolicyPointExecution>().AnyAsync(x => x.ParentTaskId == otherTask));
        }
        Assert.False(await db.Set<FieldDiscoveryGrant>().AnyAsync(x => x.ParentTaskId == task));
        using var finished = await Post(crew, path + "/finishes",
            new FieldPointExecutionInput(Guid.NewGuid(), start.GetProperty("point").GetProperty("startOriginId").GetGuid()), started.Headers.ETag!.Tag);
        var finish = await Body(finished, HttpStatusCode.Created);
        for (var i = 0; i < 3; i++) photos.Add(await Upload(factory, crew, source.Project, point, "AFTER", (byte)(130 + i)));
        using var submittedResult = await Post(crew, path + "/submissions", new FieldPointResultInput(Guid.NewGuid(), assessmentId,
            start.GetProperty("point").GetProperty("startOriginId").GetGuid(),
            finish.GetProperty("point").GetProperty("finishOriginId").GetGuid(), photos.ToArray()), finished.Headers.ETag!.Tag);
        var result = await Body(submittedResult, HttpStatusCode.Created);
        string reviewVersion = submittedResult.Headers.ETag!.Tag;
        if (condition == "discovered")
        {
            using var deniedReview = await Post(pm, path + "/reviews",
                new FieldPointReviewInput(Guid.NewGuid(), result.GetProperty("entryId").GetGuid(), "ACCEPT", "Source must be accepted first"),
                submittedResult.Headers.ETag!.Tag);
            Assert.Equal("point_source_decision_required", (await Body(deniedReview, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var readSource = await pm.GetAsync(path);
            var actualSource = await Body(readSource, HttpStatusCode.OK);
            using var decision = await Post(pm, prefix + $"/field-observations/{point}/decisions",
                new FieldDiscoveryDecisionInput(Guid.NewGuid(), "KEEP_NEW", "PM independently verifies actual discovered source", null),
                Quote(actualSource.GetProperty("sourceVersion").GetString()!));
            await Body(decision, HttpStatusCode.Created);
            using var sourceChangedPoint = await pm.GetAsync(path);
            await Body(sourceChangedPoint, HttpStatusCode.OK);
            reviewVersion = sourceChangedPoint.Headers.ETag!.Tag;
        }
        using var review = await Post(pm, path + "/reviews",
            new FieldPointReviewInput(Guid.NewGuid(), result.GetProperty("entryId").GetGuid(), "ACCEPT", "Inspected actual complete result"), reviewVersion);
        var reviewed = await Body(review, HttpStatusCode.Created);
        using var deniedSup = await Post(sup, path + "/final-confirmation",
            new FieldPointFinalInput(Guid.NewGuid(), reviewed.GetProperty("entryId").GetGuid(), "Wrong role"), review.Headers.ETag!.Tag);
        await Body(deniedSup, HttpStatusCode.Forbidden);
        using var final = await Post(pm, path + "/final-confirmation",
            new FieldPointFinalInput(Guid.NewGuid(), reviewed.GetProperty("entryId").GetGuid(), "Actual PM final"), review.Headers.ETag!.Tag);
        Assert.Equal("CONFIRMED", (await Body(final, HttpStatusCode.Created)).GetProperty("point").GetProperty("state").GetString());
        Assert.Equal(FieldInspectionTaskStatus.InProgress, (await db.FieldInspectionTasks.AsNoTracking().SingleAsync(x => x.Id == task)).Status);
        if (withoutCoverage || condition == "coverage-partial")
        {
            using var historyResponse = await pm.GetAsync(path + "/history");
            var history = await Body(historyResponse, HttpStatusCode.OK);
            Assert.Equal("CONFIRMED", history.GetProperty("point").GetProperty("state").GetString());
            var entries = history.GetProperty("entries").EnumerateArray().ToArray();
            Assert.Single(entries, x => x.GetProperty("kind").GetString() == "START");
            Assert.Single(entries, x => x.GetProperty("kind").GetString() == "CONFIRMED");
            if (historicalAssessment is not null)
            {
                var historicalEntry = Assert.Single(entries, x => x.GetProperty("id").GetGuid() == historicalAssessment.Id);
                Assert.Equal(historicalAssessment.ContentHash, historicalEntry.GetProperty("contentHash").GetString());
                Assert.Equal("FIELD_COVERAGE_UNVERIFIED", Assert.Single(historicalEntry.GetProperty("payload")
                    .GetProperty("admissionReasons").EnumerateArray()).GetString());
            }
            Assert.Equal(withoutCoverage ? 0 : 1, await coverageMappings.CountAsync());
        }
    }


    private static void AssertPolicyModelParity(RoadGuardDbContext context)
    {
        // A fresh snapshot is required after IMigrator finalized its cached snapshot model.
        var snapshot = ((Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot)Activator.CreateInstance(
            context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsAssembly>().ModelSnapshot!.GetType())!).Model;
        var differences = context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsModelDiffer>().GetDifferences(
            context.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IModelRuntimeInitializer>().Initialize(snapshot, true).GetRelationalModel(),
            context.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model.GetRelationalModel());
        Assert.True(differences.Count == 0, string.Join(Environment.NewLine,
            differences.Select(x => x.GetType().Name + ":" + JsonSerializer.Serialize(x, x.GetType()))));
    }

    [Fact]
    public async Task PolicyMigrationsRoundTripEmptyOwnedDatabaseAndKeepModelParity()
    {
        var isolated = new AuthenticationSqlServerFixture();
        await isolated.InitializeAtMigrationAsync("20261220191419_ReportDuplicateReview");
        try
        {
            await using var context = isolated.CreateDbContext();
            var migrator = context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            await migrator.MigrateAsync();
            AssertPolicyModelParity(context);
            await migrator.MigrateAsync("20261220191419_ReportDuplicateReview");
            await migrator.MigrateAsync();
            AssertPolicyModelParity(context);
            Assert.Equal(0, await context.Set<FieldPolicyPointExecution>().CountAsync());
            var applied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
            Assert.EndsWith("_OfflineFieldPolicyPointBindings", applied[^2], StringComparison.Ordinal);
            Assert.Equal("20261221133422_NormalRepairLots", applied[^1]);
            var retained = await GenuineProtectedSource.Seed(context, isolated);
            var prepared = await ND01OriginalWindowFixture.Prepare(context,
                new(retained.Pm, retained.Crew, retained.Supervisor, retained.Project, retained.Road, retained.Route, retained.Set, retained.Defect));
            using var keys = prepared.Keys;
            var policy = await context.Set<RepairPolicyRevision>().SingleAsync(x => x.ProjectId == retained.Project);
            var segment = await context.RoadSegments.SingleAsync(x => x.SegmentSetId == retained.Set);
            var now = DateTimeOffset.UtcNow;
            var policySet = FieldPolicySetRevision.Publish(Guid.NewGuid(), retained.Project, retained.Pm, "Retained owned policy set",
                [new(policy.Id, retained.Route, segment.Id, 1, 2, 0, 1)], now.AddMinutes(-1), now.AddHours(3), now);
            context.Add(policySet); await context.SaveChangesAsync();
            var rejected = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => migrator.MigrateAsync("20261220191419_ReportDuplicateReview"));
            Assert.Equal(53429, rejected.Number);
            Assert.True(await context.Set<FieldPolicySetRevision>().AnyAsync(x => x.Id == policySet.Id));
            Assert.True(await context.Defects.AnyAsync(x => x.Id == retained.Defect));
            await migrator.MigrateAsync();
            AssertPolicyModelParity(context);
        }
        finally { await isolated.DisposeAsync(); }
    }

}
