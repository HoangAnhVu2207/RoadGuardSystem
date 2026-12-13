using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.DTOs.Projects;

namespace RoadGuardSystem.MobileFixture;

internal sealed partial class Fixture
{
    private async Task RouteSegmentAsync(string caseSet)
    {
        routeSegmentMode = true;
        // Separate journal/project/run, even when the owned stack also holds unconsumed app cases.
        await RouteFoundationAsync(caseSet);
        await AssertNoPavementAsync("geometry-published");
        await RouteFieldAsync(caseSet);
        await AssertNoPavementAsync("field-and-observations");
        await JourneyAsync(caseSet + "-ft");
        await AssertNoPavementAsync("fast-track-hybrid-and-signed");
        await RouteNormalAsync(caseSet);
        await AssertNoPavementAsync("normal-closeout");
        await RouteDroneAsync(caseSet);
        await RouteDroneReadbackAsync(caseSet);
        await AssertNoPavementAsync("drone-upload");
        await RouteLegacyAsync(caseSet);
        await RouteLegacyProofAsync(caseSet);
        await AssertNoPavementAsync("legacy-separate-project");
        await RouteWidthRevisionAsync(caseSet);
        await AssertNoPavementAsync("final");
    }

    private async Task RouteFoundationAsync(string name)
    {
        var handover = await UploadAsync("supervisor", name + ":staged-handover", "HANDOVER_STAGING", null);
        var opened = journal.Steps[name + ":staged-handover:open"].Reply!;
        var upload = await SendAsync("supervisor", "/api/v1/uploads/" + opened.Body.GetProperty("id").GetGuid());
        var created = await OnceAsync("supervisor", name + ":project", "/api/v1/projects", new
        {
            code = "ROUTE-" + Id(name).ToString("N"),
            name = "Owned route/segment fixture " + name,
            primaryPmId = Actor("pm-a").Id,
            handoverDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2),
            warrantyEndDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1),
            handoverFileIds = new[] { handover },
            engineeringUtmSrid = 32648
        }, upload.ETag);
        project = created.Body.GetProperty("id").GetGuid(); root = $"/api/v1/projects/{project}";
        type = "SIGNED_" + owner[..16];
        // Actor catalog/extra project memberships are infrastructure bootstrap, not a project API claim.
        // Project and primary PM above are created by the production project/handover API.
        foreach (var key in new[] { "crew-a", "operator-a" })
        {
            if (!await db.ProjectMembers.AnyAsync(x => x.ProjectId == project && x.UserId == Actor(key).Id))
                db.Add(new ProjectMember
                {
                    Id = Id(name + ":member:" + key),
                    ProjectId = project,
                    UserId = Actor(key).Id,
                    RoleCode = (UserRoleCode)Actor(key).Role,
                    Status = ProjectMemberStatus.Active,
                    ValidFrom = new(2000, 1, 1)
                });
        }
        if (!await db.DefectTypes.AnyAsync(x => x.Code == type)) db.Add(DefectType.Create(type, "Owned synthetic route fixture measurement"));
        await db.SaveChangesAsync();
        var input = RouteInput();
        var draft = await OnceAsync("pm-a", name + ":geometry-draft", root + "/road-geometry-drafts", input);
        var draftPath = root + "/road-geometry-drafts/" + draft.Body.GetProperty("id").GetGuid();
        if (!journal.Smoke.ContainsKey(name + ":geometry"))
        {
            var preview = await SendAsync("pm-a", draftPath + "/preview", new { }, expected: 200);
            Require(preview.Body.GetProperty("lengthMeters").GetDouble() == 1000, "Preview metric length differs.");
            foreach (var failure in new[] { "gap", "overlap", "width" })
            {
                var bad = input with
                {
                    RoadCode = "INVALID-" + failure,
                    WidthProfile = failure switch
                    {
                        "gap" => [new(0, 400, 7), new(401, 1000, 8)],
                        "overlap" => [new(0, 401, 7), new(400, 1000, 8)],
                        _ => [new(0, 400, 7), new(400, 1000, 11)]
                    }
                };
                var refused = await OnceAsync("pm-a", name + ":invalid:" + failure, root + "/road-geometry-drafts", bad, expected: 422);
                Require(refused.Body.GetProperty("code").GetString() == "geometry_validation_failed", "Invalid width creation contract differs.");
            }
        }
        var submitted = await OnceAsync("pm-a", name + ":geometry-submit", draftPath + "/submit", new { }, draft.ETag);
        var confirmed = await OnceAsync("supervisor", name + ":geometry-confirm", draftPath + "/confirm",
            new GeometryConfirmInput(null, DateTimeOffset.UtcNow.AddDays(-1), "Confirm owned route width baseline"), submitted.ETag);
        road = confirmed.Body.GetProperty("roadSectionId").GetGuid(); route = confirmed.Body.GetProperty("routeVersionId").GetGuid();
        var routePath = root + $"/road-sections/{road}/versions/{route}";
        var originalHash = confirmed.Body.GetProperty("geometryHash").GetString();
        if (!journal.Smoke.ContainsKey(name + ":geometry"))
        {
            var locked = await SendAsync("pm-a", draftPath, input, Guid.NewGuid().ToString(),
                (await SendAsync("pm-a", draftPath)).ETag, 409, HttpMethod.Put);
            Require(locked.Body.GetProperty("code").GetString() == "road_geometry_submission_locked", "Confirmed draft was editable or changed its lock contract.");
        }
        var first = await OnceAsync("pm-a", name + ":set-create", routePath + "/segment-sets", new SegmentDefinition(250));
        var firstId = first.Body.GetProperty("id").GetGuid(); var setPath = routePath + "/segment-sets/" + firstId;
        var edited = await OnceAsync("pm-a", name + ":set-edit", setPath, new SegmentDefinition(200), first.ETag, 200, HttpMethod.Put);
        if (!journal.Smoke.ContainsKey(name + ":geometry"))
        {
            await SendAsync("pm-a", setPath, new SegmentDefinition(100), Guid.NewGuid().ToString(), first.ETag, 412, HttpMethod.Put);
            await SendAsync("pm-a", setPath + "/publish", new SegmentPublishInput(firstId, "Wrong current publication"), Guid.NewGuid().ToString(), edited.ETag, 409);
        }
        await OnceAsync("pm-a", name + ":set-publish", setPath + "/publish", new SegmentPublishInput(null, "Publish first route-only set"), edited.ETag, 200);
        var second = await OnceAsync("pm-a", name + ":set-replacement", routePath + "/segment-sets", new SegmentDefinition(250));
        set = second.Body.GetProperty("id").GetGuid();
        var secondPath = routePath + "/segment-sets/" + set;
        if (!journal.Smoke.ContainsKey(name + ":geometry"))
            await SendAsync("pm-a", secondPath + "/publish", new SegmentPublishInput(null, "Stale publication expectation"), Guid.NewGuid().ToString(), second.ETag, 409);
        var published = await OnceAsync("pm-a", name + ":set-republish", secondPath + "/publish",
            new SegmentPublishInput(firstId, "Publish replacement route-only set"), second.ETag, 200);
        var package = await SendAsync("pm-a", root + $"/geometry-package?routeVersionId={route}&segmentSetId={set}");
        var routeRead = package.Body.GetProperty("route");
        Require(SameJson(routeRead.GetProperty("widthProfile"), confirmed.Body.GetProperty("widthProfile")) &&
            routeRead.GetProperty("geometryHash").GetString() == originalHash && package.ETag is not null,
            "Segment publication changed confirmed width/hash or lost package version.");
        Require((await SendAsync("pm-a", setPath)).Body.GetProperty("status").GetString() == "SUPERSEDED", "Previous set was not superseded.");
        if (!journal.Smoke.ContainsKey(name + ":geometry"))
        {
            var step = journal.Steps[name + ":set-republish"];
            var replay = await SendAsync(step.Actor, step.Path, step.Input, step.Key, step.Version, 200);
            Require(SameJson(replay.Body, published.Body), "Publish replay changed its receipt.");
            Require(await db.RoadSectionVersions.CountAsync(x => x.RoadSectionId == road) == 1, "Geometry confirmation duplicated a route version.");
            journal.Smoke.Add(name + ":geometry", JsonSerializer.SerializeToElement(new
            {
                projectId = project,
                roadId = road,
                routeVersionId = route,
                segmentSetId = set,
                originalHash,
                widths = routeRead.GetProperty("widthProfile"),
                source = "HTTP_TCP_PROJECT_GEOMETRY_SEGMENTS"
            }, Json));
            await SaveAsync();
        }
    }

    private static GeometryDraftInput RouteInput() => new("COORDINATES", 32648, 1000,
        "Owned synthetic metric route, not surveyed", [new(500000, 1100000), new(501000, 1100000)], null, null, null,
        [new(0, 400, 7), new(400, 1000, 8)], 10, RoadCode: "ROUTE-ONLY", RoadName: "Owned multi-width route");

    private async Task AssertNoPavementAsync(string stage)
    {
        var layouts = await db.Set<PavementLayoutRevision>().AsNoTracking().CountAsync(x => x.ProjectId == project);
        var maps = await db.Set<GeometryMapPublication>().AsNoTracking().CountAsync(x => x.ProjectId == project);
        var refs = await (from file in db.Set<PavementSourceFileReference>().AsNoTracking()
                          join layout in db.Set<PavementLayoutRevision>().AsNoTracking() on file.LayoutRevisionId equals layout.Id
                          where layout.ProjectId == project
                          select file.Id).CountAsync();
        Require(layouts == 0 && maps == 0 && refs == 0, "Route-only project unexpectedly produced pavement data.");
        journal.Smoke["zero-pavement:" + stage] = JsonSerializer.SerializeToElement(new { projectId = project, stage, layouts, maps, sourceReferences = refs }, Json);
        await SaveAsync();
    }

    private async Task RouteWidthRevisionAsync(string name)
    {
        if (journal.Smoke.ContainsKey(name + ":width-revision")) return;
        var old = await SendAsync("pm-a", root + $"/road-sections/{road}/versions/{route}/geometry");
        var draft = await OnceAsync("pm-a", name + ":width-draft", root + $"/road-sections/{road}/geometry-drafts",
            RouteInput() with { ChangeReason = "New reviewed width revision", WidthProfile = [new(0, 400, 8), new(400, 1000, 9)] });
        var path = root + "/road-geometry-drafts/" + draft.Body.GetProperty("id").GetGuid();
        var submit = await OnceAsync("pm-a", name + ":width-submit", path + "/submit", new { }, draft.ETag);
        var next = await OnceAsync("supervisor", name + ":width-confirm", path + "/confirm",
            new GeometryConfirmInput(route, DateTimeOffset.UtcNow, "Review and confirm changed width"), submit.ETag);
        var historical = await SendAsync("pm-a", root + $"/road-sections/{road}/versions/{route}/geometry");
        Require(SameJson(historical.Body.GetProperty("widthProfile"), old.Body.GetProperty("widthProfile")) &&
            historical.Body.GetProperty("geometryHash").GetString() == old.Body.GetProperty("geometryHash").GetString() &&
            next.Body.GetProperty("geometryHash").GetString() != old.Body.GetProperty("geometryHash").GetString(), "Width revision rewrote historical geometry or missed width hash.");
        journal.Smoke.Add(name + ":width-revision", JsonSerializer.SerializeToElement(new
        {
            originalRouteVersionId = route,
            newRouteVersionId = next.Body.GetProperty("routeVersionId").GetGuid(),
            oldWidthPreserved = true,
            newHash = true
        }, Json));
        await SaveAsync();
    }
}
