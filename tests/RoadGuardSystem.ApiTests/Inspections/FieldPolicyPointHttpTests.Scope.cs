using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class FieldPolicyPointHttpTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlinePolicyStartsAllowOverlappingIndependentWorkButRejectAnExistingLinkedReservation(bool targetInsertedFirst)
        => await ExerciseScope(targetInsertedFirst, false);

    [Fact]
    public async Task LateLinksToOneDefectAllowOnlyOneConfirmationAndRetainBothSubmissions()
        => await ExerciseScope(false, true);

    private async Task ExerciseScope(bool targetInsertedFirst, bool lateLinks)
    {
        await using var storage = await OwnedWebMinio.StartAsync(createBucket: true);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services => storage.Configure(services), allowExternalStorage: true);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var prior = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = prior.Keys;
        using var pm = await Login(factory, source.Pm);
        using var crew = await Login(factory, source.Crew);
        var otherCrew = await sql.CreateUserAsync($"scope-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        db.Add(new ProjectMember
        {
            Id = Guid.NewGuid(),
            ProjectId = source.Project,
            UserId = otherCrew.Id,
            RoleCode = UserRoleCode.RepairCrew,
            ValidFrom = new(2000, 1, 1),
            Status = ProjectMemberStatus.Active
        });
        await db.SaveChangesAsync();
        using var otherCrewSession = await Login(factory, otherCrew.Id);
        factory.Services.GetRequiredService<IConfiguration>()["Features:FieldPointPolicyAuthorityEnabled"] = "true";
        await FinishPreviousRepair(db, source, prior);

        var firstInserted = await AddPolicyBatchDefect(source);
        var secondInserted = await AddPolicyBatchDefect(source);
        var (unrelated, target) = targetInsertedFirst ? (secondInserted, firstInserted) : (firstInserted, secondInserted);
        var formalDefect = await AddPolicyBatchDefect(source);
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().SingleAsync(x => x.ProjectId == source.Project);
        var segment = await db.RoadSegments.AsNoTracking().SingleAsync(x => x.SegmentSetId == source.Set);
        var prefix = $"/api/v1/projects/{source.Project}";
        var policySetId = Guid.NewGuid();
        var scope = new RepairActualScopeData(source.Road, source.Route, source.Set, null, null, 1.2m, 1.6m, .2m, .6m);
        using var published = await Post(pm, prefix + "/field-policy-sets", new
        {
            originId = policySetId,
            name = "Independent work at the same station",
            rules = new[] { new FieldPolicySetRule(policy.Id, source.Route, segment.Id, 1.2m, 1.6m, .2m, .6m) },
            effectiveFrom = DateTimeOffset.UtcNow.AddMinutes(-1),
            effectiveTo = DateTimeOffset.UtcNow.AddHours(3)
        });
        await Body(published, HttpStatusCode.Created);

        async Task VerifyFormalScope(Guid defectId, bool eligible)
        {
            var path = prefix + "/repair-packages";
            var chainage = FormattableString.Invariant($"&scope.fromMeters={scope.FromMeters}&scope.toMeters={scope.ToMeters}");
            var offsets = FormattableString.Invariant($"&scope.offsetFromMeters={scope.OffsetFromMeters}&scope.offsetToMeters={scope.OffsetToMeters}");
            var query = $"?defectId={defectId}&scope.physicalRoadId={scope.PhysicalRoadId}&scope.routeVersionId={scope.RouteVersionId}" +
                $"&scope.segmentSetId={scope.SegmentSetId}" + chainage + offsets;
            using var eligibility = await pm.GetAsync(path + "/eligibility" + query);
            var readback = await Body(eligibility, HttpStatusCode.OK);
            Assert.Equal(eligible, readback.GetProperty("eligible").GetBoolean());
            var version = Convert.ToBase64String(await db.Defects.Where(x => x.Id == defectId)
                .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
            using var creation = await Post(pm, path, new
            {
                defectId,
                defectVersion = version,
                obligations = new[] { new { kind = "FORMAL_REPAIR", mandatory = true, scope, reason = "Owned formal scope" } },
                reason = "Verify formal scope against online policy points"
            }, Quote(version));
            var result = await Body(creation, eligible ? HttpStatusCode.Created : HttpStatusCode.Conflict);
            if (!eligible)
                Assert.Equal("field_point_active_scope_conflict", result.GetProperty("code").GetString());
        }

        async Task<(string Path, Guid Assignment)> CreateTask((Guid Id, string Version) defect, Guid crewId, HttpClient session)
        {
            using var created = await Post(pm, prefix + "/field-inspection-tasks", new
            {
                defectId = defect.Id,
                defectVersion = defect.Version,
                sourceKind = "REPORTER",
                routeVersionId = source.Route,
                segmentSetId = source.Set,
                purpose = "PRE_MEASUREMENT",
                requiredMeasurementType = 1,
                measurementScope = JsonSerializer.Serialize(new
                {
                    scope.PhysicalRoadId,
                    scope.RouteVersionId,
                    scope.SegmentSetId,
                    segmentId = segment.Id,
                    scope.FromMeters,
                    scope.ToMeters,
                    scope.OffsetFromMeters,
                    scope.OffsetToMeters
                }, Json),
                assignedToUserId = crewId,
                dueAt = DateTimeOffset.UtcNow.AddHours(2),
                measurementExecutionMode = FieldPolicyPointRules.ConditionalRepair,
                policySetRevisionId = policySetId
            });
            var id = (await Body(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
            var path = prefix + $"/field-inspection-tasks/{id}";
            using var task = await session.GetAsync(path);
            await Body(task, HttpStatusCode.OK);
            using var accepted = await Post(session, path + "/accept", new { reason = "Read exact assigned work" }, task.Headers.ETag!.Tag);
            await Body(accepted, HttpStatusCode.Created);
            using var started = await Post(session, path + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow },
                accepted.Headers.ETag!.Tag);
            await Body(started, HttpStatusCode.Created);
            var assignment = await db.FieldInspectionAssignments.AsNoTracking().SingleAsync(x =>
                x.FieldInspectionTaskId == id && x.Status == FieldInspectionAssignmentStatus.Active);
            return (path, assignment.Id);
        }

        async Task<(Guid PointId, string Path, Guid AssessmentId, string Version, JsonElement Result, List<FieldPointPhotoInput> Photos)> PreparePoint(
            (string Path, Guid Assignment) parent, HttpClient session, bool linkTarget = false)
        {
            var pointId = Guid.NewGuid();
            var path = prefix + $"/field-repair-points/{pointId}";
            using var task = await session.GetAsync(parent.Path);
            await Body(task, HttpStatusCode.OK);
            using var recorded = await Post(session, parent.Path + "/repair-points", new
            {
                clientObservationId = pointId,
                assignmentId = parent.Assignment,
                flowVersion = 3,
                subjectKind = linkTarget || lateLinks ? FieldPolicyPointRules.DiscoveredSource : FieldPolicyPointRules.AssignedDefect
            }, task.Headers.ETag!.Tag);
            await Body(recorded, HttpStatusCode.Created);
            var photos = new List<FieldPointPhotoInput>();
            for (var i = 0; i < 3; i++)
            {
                photos.Add(await Upload(factory, session, source.Project, pointId, "BEFORE", (byte)(70 + i)));
                photos.Add(await Upload(factory, session, source.Project, pointId, "MEASUREMENT", (byte)(80 + i)));
            }
            var facts = new FieldPolicyAssessmentFacts(policy.DefectTypeCode, DefectSeverity.Low, DateTimeOffset.UtcNow,
                new("POSITION_CHECKLIST", "SEGMENT_MARKINGS_CONFIRMED", null, null, ObservedSegmentId: segment.Id,
                    ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1.4), scope,
                [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null,
                    "on road", "depth gauge", "measurement", "FIELD")], new() { ["DANGER"] = false }, policy.ChecklistVersion);
            using var current = await session.GetAsync(path);
            var view = await Body(current, HttpStatusCode.OK);
            var version = current.Headers.ETag!.Tag;
            if (linkTarget || lateLinks)
            {
                var evidence = photos.Where(x => x.Purpose == "BEFORE").Select(x =>
                    new FieldDiscoveryPhotoInput(x.FileId, x.ChecksumSha256, null, null, x.CapturedAt)).ToArray();
                using var publishedSource = await Post(session, path + "/source-submissions",
                    new FieldDiscoverySubmitInput(Guid.NewGuid(), null, "Observe potentially duplicated work", facts.DefectTypeCode,
                        facts.Severity, facts.ObservedAt, facts.LocationProof, facts.Scope, facts.Measurements, facts.StopConditions,
                        evidence, facts.ChecklistVersion), Quote(view.GetProperty("sourceVersion").GetString()!));
                await Body(publishedSource, HttpStatusCode.Created);
                if (!lateLinks)
                {
                    using var targetDecision = await Post(pm, prefix + $"/field-observations/{pointId}/decisions",
                        new FieldDiscoveryDecisionInput(Guid.NewGuid(), "LINK_EXISTING", "Same defect and repair footprint", target.Id,
                            target.Version), publishedSource.Headers.ETag!.Tag);
                    await Body(targetDecision, HttpStatusCode.Created);
                }
                using var refreshed = await session.GetAsync(path);
                await Body(refreshed, HttpStatusCode.OK);
                version = refreshed.Headers.ETag!.Tag;
            }
            using var assessed = await Post(session, path + "/assessments",
                new FieldPointAssessmentRequest(Guid.NewGuid(), null, photos.ToArray(), facts), version);
            var result = await Body(assessed, HttpStatusCode.Created);
            return (pointId, path, result.GetProperty("entryId").GetGuid(), assessed.Headers.ETag!.Tag, result, photos);
        }

        var unrelatedTask = await CreateTask(unrelated, source.Crew, crew);
        var targetTask = await CreateTask(target, otherCrew.Id, otherCrewSession);
        var first = await PreparePoint(unrelatedTask, crew);
        var second = await PreparePoint(targetTask, otherCrewSession);
        Task<HttpResponseMessage> Start(HttpClient session, string path, Guid assessmentId, string version) =>
            Post(session, path + "/starts", new FieldPointExecutionInput(Guid.NewGuid(), assessmentId), version);

        static async Task AssertScopeDenial(HttpResponseMessage denied)
        {
            var error = await Body(denied, HttpStatusCode.Conflict);
            Assert.Equal("point_admission_denied", error.GetProperty("code").GetString());
            Assert.Contains(error.GetProperty("reasonCodes").EnumerateArray(), x => x.GetString() == "FIELD_SCOPE_CONFLICT");
        }

        if (lateLinks)
        {
            async Task<(string Path, Guid Submission, string Version)> Submit(HttpClient session,
                Guid id, string path, Guid assessment, string version, List<FieldPointPhotoInput> photos)
            {
                using var started = await Start(session, path, assessment, version);
                var origin = (await Body(started, HttpStatusCode.Created)).GetProperty("point").GetProperty("startOriginId").GetGuid();
                using var finished = await Post(session, path + "/finishes",
                    new FieldPointExecutionInput(Guid.NewGuid(), origin), started.Headers.ETag!.Tag);
                var finish = (await Body(finished, HttpStatusCode.Created)).GetProperty("point").GetProperty("finishOriginId").GetGuid();
                for (var i = 0; i < 3; i++)
                    photos.Add(await Upload(factory, session, source.Project, id, "AFTER", (byte)(130 + i)));
                using var submitted = await Post(session, path + "/submissions",
                    new FieldPointResultInput(Guid.NewGuid(), assessment, origin, finish, photos.ToArray()), finished.Headers.ETag!.Tag);
                var submission = (await Body(submitted, HttpStatusCode.Created)).GetProperty("entryId").GetGuid();
                using var read = await pm.GetAsync(path);
                var snapshot = await Body(read, HttpStatusCode.OK);
                var current = await db.Defects.AsNoTracking().Where(x => x.Id == formalDefect.Id)
                    .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync();
                using var link = await Post(pm, prefix + $"/field-observations/{id}/decisions",
                    new FieldDiscoveryDecisionInput(Guid.NewGuid(), "LINK_EXISTING", "Late identification", formalDefect.Id,
                        Convert.ToBase64String(current)), Quote(snapshot.GetProperty("sourceVersion").GetString()!));
                await Body(link, HttpStatusCode.Created);
                using var linked = await pm.GetAsync(path);
                await Body(linked, HttpStatusCode.OK);
                return (path, submission, linked.Headers.ETag!.Tag);
            }

            var a = await Submit(crew, first.PointId, first.Path, first.AssessmentId, first.Version, first.Photos);
            var b = await Submit(otherCrewSession, second.PointId, second.Path, second.AssessmentId, second.Version, second.Photos);
            async Task<(Guid Review, string Version)> Approve((string Path, Guid Submission, string Version) item)
            {
                using var review = await Post(pm, item.Path + "/reviews",
                    new FieldPointReviewInput(Guid.NewGuid(), item.Submission, "ACCEPT", "Evidence checked"), item.Version);
                return ((await Body(review, HttpStatusCode.Created)).GetProperty("entryId").GetGuid(), review.Headers.ETag!.Tag);
            }
            var ra = await Approve(a);
            var rb = await Approve(b);
            using var accepted = await Post(pm, a.Path + "/final-confirmation",
                new FieldPointFinalInput(Guid.NewGuid(), ra.Review, "Confirm once"), ra.Version);
            await Body(accepted, HttpStatusCode.Created);
            using var duplicate = await Post(pm, b.Path + "/final-confirmation",
                new FieldPointFinalInput(Guid.NewGuid(), rb.Review, "Do not double count"), rb.Version);
            await AssertScopeDenial(duplicate);
            using var retry = await Post(pm, b.Path + "/reviews",
                new FieldPointReviewInput(Guid.NewGuid(), b.Submission, "ACCEPT", "Recheck late link"), rb.Version);
            await AssertScopeDenial(retry);
            using var reject = await Post(pm, b.Path + "/reviews",
                new FieldPointReviewInput(Guid.NewGuid(), b.Submission, "REJECT", "Duplicate result, preserve evidence"), rb.Version);
            await Body(reject, HttpStatusCode.Created);
            var entries = db.Set<FieldPolicyPointEntry>().AsNoTracking()
                .Where(x => x.PointId == first.PointId || x.PointId == second.PointId);
            Assert.Equal(2, await entries.CountAsync(x => x.Kind == "SUBMISSION"));
            Assert.Equal(1, await entries.CountAsync(x => x.Kind == "CONFIRMED"));
            return;
        }

        Guid linkedId;
        Guid targetStartId;
        if (targetInsertedFirst)
        {
            var responses = await Task.WhenAll(Start(crew, first.Path, first.AssessmentId, first.Version),
                Start(otherCrewSession, second.Path, second.AssessmentId, second.Version));
            using var firstStarted = responses[0];
            using var secondStarted = responses[1];
            await Body(firstStarted, HttpStatusCode.Created);
            await Body(secondStarted, HttpStatusCode.Created);
            await VerifyFormalScope(formalDefect.Id, eligible: true);

            var linked = await PreparePoint(unrelatedTask, crew, linkTarget: true);
            Assert.Contains(linked.Result.GetProperty("reasonCodes").EnumerateArray(), x => x.GetString() == "FIELD_SCOPE_CONFLICT");
            using var denied = await Start(crew, linked.Path, linked.AssessmentId, linked.Version);
            await AssertScopeDenial(denied);
            linkedId = linked.PointId;
            targetStartId = second.PointId;
        }
        else
        {
            using var firstStarted = await Start(crew, first.Path, first.AssessmentId, first.Version);
            await Body(firstStarted, HttpStatusCode.Created);
            await VerifyFormalScope(formalDefect.Id, eligible: true);
            var linked = await PreparePoint(unrelatedTask, crew, linkTarget: true);
            Assert.DoesNotContain(linked.Result.GetProperty("reasonCodes").EnumerateArray(), x => x.GetString() == "FIELD_SCOPE_CONFLICT");
            var responses = await Task.WhenAll(Start(otherCrewSession, second.Path, second.AssessmentId, second.Version),
                Start(crew, linked.Path, linked.AssessmentId, linked.Version));
            using var assignedStart = responses[0];
            using var linkedStart = responses[1];
            Assert.Single(responses.Where(x => x.StatusCode == HttpStatusCode.Created));
            await AssertScopeDenial(Assert.Single(responses.Where(x => x.StatusCode == HttpStatusCode.Conflict)));
            linkedId = linked.PointId;
            targetStartId = assignedStart.StatusCode == HttpStatusCode.Created ? second.PointId : linked.PointId;
        }
        await VerifyFormalScope(target.Id, eligible: false);

        var ids = new[] { first.PointId, second.PointId, linkedId };
        var startPointIds = await db.Set<FieldPolicyPointEntry>().AsNoTracking()
            .Where(x => ids.Contains(x.PointId) && x.Kind == "START").Select(x => x.PointId).ToArrayAsync();
        Assert.Equal(2, startPointIds.Length);
        Assert.Contains(first.PointId, startPointIds);
        Assert.Contains(targetStartId, startPointIds);
    }
}
