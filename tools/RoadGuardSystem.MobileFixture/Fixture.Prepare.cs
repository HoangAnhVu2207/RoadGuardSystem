using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.MobileFixture;

internal sealed partial class Fixture
{
    public async Task RunAsync(string action, string caseSet)
    {
        if (action == "route-segment")
        {
            await RouteSegmentAsync(caseSet);
            await ExportAsync();
            Console.WriteLine($"Owned route/segment checks complete: {caseSet}; no production or existing app cases used.");
            return;
        }
        await FoundationAsync();
        if (action == "journey") await JourneyAsync(caseSet);
        if (action is "prepare" or "smoke")
        {
            if (!journal.Sets.ContainsKey(caseSet))
            {
                var cases = new List<object>();
                foreach (var name in new[] { "DEFECT_NOT_OBSERVED", "SITE_INACCESSIBLE", "FAST_TRACK" })
                    cases.Add(await PrepareCaseAsync(caseSet + ":" + name, name));
                journal.Sets.Add(caseSet, JsonSerializer.SerializeToElement(cases, Json));
                await SaveAsync();
            }
            if (action == "smoke") await SmokeAsync(caseSet);
        }
        await ExportAsync();
        Console.WriteLine($"Owned persistent fixture {action} complete: {caseSet}; manifest contains IDs, private credentials remain separate.");
    }

    private async Task FoundationAsync()
    {
        project = Id("project"); road = Id("road"); route = Id("route"); set = Id("set");
        type = "SIGNED_" + owner[..16]; root = $"/api/v1/projects/{project}";
        var existing = await db.Projects.SingleOrDefaultAsync(p => p.Id == project);
        if (existing is not null)
        {
            Require(existing.ProjectCode == "SIGNED-" + owner[..12], "Foundation collision; not adopting it.");
            return;
        }
        // Minimal, explicitly owned local bootstrap: staff accounts come from the existing isolated
        // Sandbox bootstrap; project memberships and metric source geometry are synthetic foundations.
        var now = DateTimeOffset.UtcNow;
        var p = Project.Create(project, "SIGNED-" + owner[..12], "Owned signed Mobile fixture " + owner[..8], null, null, null, null, now);
        var r = RoadSection.Create(road, project, "Synthetic local road, not surveyed");
        var geometry = new GeometryFactory(new PrecisionModel(), 32648).CreateLineString([new(500000, 1100000), new(600000, 1100000)]);
        var v = RoadSectionVersion.Create(route, road, 1, true, geometry, now, "Owned synthetic metric foundation");
        var s = RoadSegmentSet.Create(set, route);
        var segment = RoadSegment.Create(Id("segment"), set, route, 1); segment.SetGeometry(0, 100000, 0, geometry);
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.AddRange(p, r, v, s, segment, DefectType.Create(type, "Synthetic signed fixture pothole"),
            ProjectMember.CreatePrimaryProjectManager(Id("pm-member"), project, Actor("pm-a").Id, new(2000, 1, 1)));
        foreach (var key in new[] { "supervisor", "crew-a" })
            db.Add(new ProjectMember
            {
                Id = Id(key + "-member"),
                ProjectId = project,
                UserId = Actor(key).Id,
                RoleCode = (UserRoleCode)Actor(key).Role,
                Status = ProjectMemberStatus.Active,
                ValidFrom = new(2000, 1, 1)
            });
        await db.SaveChangesAsync(); await transaction.CommitAsync();
    }

    private async Task<Guid> DefectAsync(string name)
    {
        var reportId = Id(name + ":report");
        var existing = await db.Set<HuyDefectSourceLink>().AsNoTracking().Where(l => l.ReportSourceId == reportId)
            .Select(l => (Guid?)l.DefectId).SingleOrDefaultAsync();
        if (existing is Guid linked) return linked;
        if (routeSegmentMode && await db.Reports.AnyAsync(r => r.Id == reportId))
            return await KeepRouteSourceAsync(name, reportId);
        var file = await UploadAsync("reporter-a", name + ":report-photo", "REPORT_PHOTO", null);
        var evidence = await SendAsync("reporter-a", $"/api/v1/reporter-evidence/files/{file}");
        var now = DateTimeOffset.UtcNow;
        // Retained source lineage is bootstrapped only inside this verified owned DB. The referenced
        // photo was uploaded/verified over the actual API and MinIO; no VERIFIED flag is fabricated.
        await using var transaction = await db.Database.BeginTransactionAsync();
        var report = Report.Create(reportId, Actor("reporter-a").Id, "Synthetic local signed fixture " + name, now,
            [VerifiedEvidenceReference.Create(Id(name + ":reference"), file, evidence.Body.GetProperty("version").GetString()!, Actor("reporter-a").Id)]);
        var incident = IncidentCase.CreateUnassigned(Id(name + ":case"), report.Id, now);
        incident.Triage(project, CaseVerificationMethod.ExistingEvidence, "Owned synthetic fixture foundation", now);
        db.AddRange(report, incident, new HuyCaseReportLink { Id = Id(name + ":link"), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        if (routeSegmentMode)
        {
            db.Entry(incident).Property<Guid?>("GeometryRouteVersionId").CurrentValue = route;
            db.Entry(incident).Property<Guid?>("GeometrySegmentSetId").CurrentValue = set;
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return await KeepRouteSourceAsync(name, reportId);
        }
        await db.SaveChangesAsync();
        var reportVersion = Convert.ToBase64String(await db.Reports.Where(r => r.Id == reportId).Select(r => EF.Property<byte[]>(r, "RowVersion")).SingleAsync());
        var geometryVersion = Convert.ToHexString(SHA256.HashData((await db.RoadSectionVersions.SingleAsync(r => r.Id == route)).Geometry.AsBinary())).ToLowerInvariant();
        var source = CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.Report, reportId, reportVersion), project, geometryVersion);
        var saved = await new CandidateDecisionRepository(db).SaveAcceptedAsync(Actor("pm-a").Id, source,
            CandidateDecisionKind.KeepNew, CandidateClassification.Create(route, type, null, DefectSeverity.Low, null),
            null, null, null, "Synthetic owned source bootstrap; no real diagnosis claimed", null, default);
        await transaction.CommitAsync();
        return saved.DefectId!.Value;
    }

    private async Task<object> PrepareCaseAsync(string name, string kind)
    {
        var defect = await DefectAsync(name);
        var version = Convert.ToBase64String(await db.Defects.AsNoTracking().Where(d => d.Id == defect).Select(d => EF.Property<byte[]>(d, "RowVersion")).SingleAsync());
        var field = root + "/field-inspection-tasks";
        var scopeFrom = 2 + journal.Sets.Count * 10;
        Guid task; Guid obligation = default; Guid? package = null; Guid? item = null; Guid? policy = null; Guid? assessment = null; Guid? first = null;
        var taskInput = new FieldTaskCreateInput(defect, version, null, "REPORTER", route, set, null, null,
            kind == "FAST_TRACK" ? "POST_REPAIR" : "PRE_MEASUREMENT", 1, "{}", "Owned synthetic fixture " + kind, Actor("crew-a").Id, DateTimeOffset.UtcNow.AddDays(2));
        if (kind is "FAST_TRACK" or "NORMAL")
        {
            var policyPath = root + "/repair-policies";
            if (kind == "FAST_TRACK")
            {
                var draft = await OnceAsync("pm-a", name + ":policy", policyPath + "/drafts",
                    new RepairPolicyDefinitionInput(type, "signed-local-v1", [new("DepressionDepth", "mm", 0, 3)], ["DANGER"], "Synthetic local policy"));
                var published = await OnceAsync("pm-a", name + ":publish", policyPath + $"/drafts/{draft.Body.GetProperty("id").GetGuid()}/publish",
                    new { reason = "Publish owned local test policy" }, draft.ETag);
                policy = published.Body.GetProperty("id").GetGuid();
            }
            var created = await OnceAsync("pm-a", name + ":package", root + "/repair-packages",
                new RepairPackageCreateInput(defect, version, [new("FORMAL_REPAIR", true,
                    new(road, route, set, null, null, scopeFrom, scopeFrom + 1, 0, 1), "Synthetic exact scope")], "Owned local fixture"), "\"" + version + "\"");
            package = created.Body.GetProperty("id").GetGuid();
            obligation = created.Body.GetProperty("unresolvedMandatoryObligationIds")[0].GetGuid();
            var proposed = await OnceAsync("pm-a", name + ":propose", root + $"/repair-packages/{package}/items",
                new RepairItemProposeInput(obligation, kind, "Synthetic local repair proposal", "signed-local-v1", "Owned fixture"), created.ETag);
            item = proposed.Body.GetProperty("id").GetGuid();
            var assignVersion = proposed.ETag;
            if (kind == "NORMAL")
                assignVersion = (await OnceAsync("supervisor", name + ":approve", root + $"/repair-packages/{package}/items/{item}/approve",
                    new { reason = "Supervisor approves owned NORMAL proposal" }, proposed.ETag)).ETag;
            await OnceAsync("pm-a", name + ":assign", root + $"/repair-packages/{package}/items/{item}/assign",
                new RepairItemAssignInput(taskInput with { Purpose = "POST_REPAIR" }, policy, "Assign Crew A in this fixture project"), assignVersion);
            var binding = await db.Set<RepairFieldTaskBinding>().AsNoTracking().SingleAsync(b => b.ItemId == item);
            task = binding.TaskId;
        }
        else task = (await OnceAsync("pm-a", name + ":create", field, taskInput)).Body.GetProperty("id").GetGuid();
        var taskRead = await SendAsync("crew-a", field + "/" + task);
        await OnceAsync("crew-a", name + ":accept", field + $"/{task}/accept", new FieldTaskActionInput("Accept owned fixture"), taskRead.ETag);
        if (kind == "FAST_TRACK")
        {
            taskRead = await SendAsync("crew-a", field + "/" + task);
            var started = await OnceAsync("crew-a", name + ":field-start", field + $"/{task}/start",
                new FieldStartInput(Id(name + ":field-start-origin"), DateTimeOffset.UtcNow), taskRead.ETag);
            first = started.Body.GetProperty("id").GetGuid();
            var before = await UploadAsync("crew-a", name + ":before", "BEFORE", task);
            var file = await db.Files.AsNoTracking().SingleAsync(f => f.Id == before);
            taskRead = await SendAsync("crew-a", field + "/" + task);
            var itemVersion = taskRead.Body.GetProperty("repairContext").GetProperty("itemVersion").GetString()!;
            var assessed = await OnceAsync("crew-a", name + ":assessment", root + $"/repair-packages/{package}/items/{item}/tasks/{task}/assessment",
                new RepairMeasurementAssessmentInput(Id(name + ":assessment-origin"), first.Value,
                    [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null, "Assigned fixture scope", "FIELD", "measured", null)],
                    [new(Id(name + ":before-capture"), before, "BEFORE", file.Checksum, file.MimeType, DateTimeOffset.UtcNow, "Observed assigned position", file.SizeBytes)],
                    new("POSITION_CHECKLIST", "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", null, null, ObservedRouteVersionId: route, ObservedChainageMeters: scopeFrom),
                    StopConditions: new() { ["DANGER"] = false }), "\"" + itemVersion + "\"");
            assessment = assessed.Body.GetProperty("id").GetGuid();
            Require(assessed.Body.GetProperty("readiness").GetString() == "READY", "Assessment incomplete; no Fast Track bypass.");
            await CoverageAsync(name, obligation);
            var eligibility = await SendAsync("crew-a", root + $"/repair-packages/{package}/items/{item}/eligibility");
            Require(eligibility.Body.GetProperty("missingReasons").GetArrayLength() == 0, "Fast Track is not execution-ready; inspect manifest and sources.");
        }
        taskRead = await SendAsync("crew-a", field + "/" + task);
        return new
        {
            name,
            kind,
            projectId = project,
            defectId = defect,
            taskId = task,
            task = taskRead.Body,
            packageId = package,
            itemId = item,
            policyRevisionId = policy,
            assessmentId = assessment,
            firstStartOriginId = first,
            createdAt = DateTimeOffset.UtcNow
        };
    }

    private async Task<Guid> KeepRouteSourceAsync(string name, Guid reportId)
    {
        var page = await SendAsync("pm-a", root + $"/candidates?sourceKind=REPORT&sourceId={reportId}&expand=true");
        var decision = await OnceAsync("pm-a", name + ":keep-new", root + "/candidate-decisions", new
        {
            sourceKind = "REPORT",
            sourceId = reportId,
            sourceVersion = page.Body.GetProperty("source").GetProperty("version").GetString(),
            geometryVersion = page.Body.GetProperty("geometryVersion").GetString(),
            decision = "KEEP_NEW",
            classification = new { defectTypeCode = type, severity = "LOW", roadSectionVersionId = route },
            reason = "PM decision over owned synthetic retained Reporter source; no AI inference claimed"
        });
        return decision.Body.GetProperty("defectId").GetGuid();
    }

    private async Task CoverageAsync(string name, Guid obligation)
    {
        // Attach permits creating the project's first document only. Reuse exactly the owned
        // document previously produced by this journal, never choose an arbitrary inventory row
        // or replace an already mapped source when adding another independent case set.
        var attachments = journal.Steps.Values.Where(s => s.Path == root + "/handover-documents" && s.Reply is not null).ToArray();
        Require(attachments.Length <= 1, "Multiple owned handover producers require explicit recovery.");
        Guid handoverFile;
        if (routeSegmentMode)
        {
            var source = journal.Steps.Values.Single(s => s.Path == "/api/v1/projects" && s.Reply is not null &&
                s.Reply.Body.GetProperty("id").GetGuid() == project);
            handoverFile = source.Input.GetProperty("handoverFileIds")[0].GetGuid();
        }
        else if (attachments.Length == 1) handoverFile = attachments[0].Input.GetProperty("fileId").GetGuid();
        else
        {
            handoverFile = await UploadAsync("supervisor", "shared:handover-file", "DOCUMENT", project);
            var initial = await SendAsync("supervisor", root + "/road-coverage");
            await OnceAsync("supervisor", "shared:handover", root + "/handover-documents", new
            { fileId = handoverFile, documentNo = "SYNTHETIC-LOCAL-" + Id("handover").ToString("N"), handoverDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2) }, initial.ETag, 200);
        }
        var basisFile = await UploadAsync("supervisor", name + ":basis-file", "MAINTENANCE_BASIS", project);
        var current = await SendAsync("supervisor", root + "/road-coverage");
        var scopes = current.Body.GetProperty("scopes").EnumerateArray();
        var scope = scopes.Single(s => s.GetProperty("obligationId").GetGuid() == obligation);
        var sources = current.Body.GetProperty("sources").EnumerateArray().ToArray();
        var handover = sources.Single(s => s.GetProperty("kind").GetString() == "HANDOVER" && s.GetProperty("fileId").GetGuid() == handoverFile);
        var basis = sources.Single(s => s.GetProperty("kind").GetString() == "MAINTENANCE_BASIS" && s.GetProperty("id").GetGuid() == basisFile);
        var input = new RoadCoverageInputDto(obligation, scope.GetProperty("scopeHash").GetString()!, handover.GetProperty("id").GetGuid(),
            handover.GetProperty("version").GetString()!, "MAINTENANCE_BASIS", basisFile, basis.GetProperty("version").GetString()!,
            DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(7), "REAL_SOURCE", "Owner-authorized isolated synthetic source-linked fixture; not a real acceptance document");
        await OnceAsync("supervisor", name + ":coverage", root + "/road-coverage", input, current.ETag);
    }

    private async Task ExportAsync()
    {
        var cases = new List<object>();
        foreach (var entry in journal.Sets)
            foreach (var item in entry.Value.EnumerateArray())
            {
                var task = await SendAsync("crew-a", root + "/field-inspection-tasks/" + item.GetProperty("taskId").GetGuid());
                object? eligibility = null;
                if (item.GetProperty("kind").GetString() == "FAST_TRACK")
                    eligibility = (await SendAsync("crew-a", root + $"/repair-packages/{item.GetProperty("packageId").GetGuid()}/items/{item.GetProperty("itemId").GetGuid()}/eligibility")).Body;
                cases.Add(new { caseSet = entry.Key, prepared = item, currentTask = task.Body, taskETag = task.ETag, currentEligibility = eligibility });
            }
        var manifest = new
        {
            owner,
            createdBy = "RoadGuardSystem.MobileFixture",
            sourceSha = Environment.GetEnvironmentVariable("RG_SIGNED_SHA"),
            sourceTree = Environment.GetEnvironmentVariable("RG_SIGNED_TREE"),
            generatedAt = DateTimeOffset.UtcNow,
            apiHost = "http://127.0.0.1:" + Environment.GetEnvironmentVariable("RG_SIGNED_API_PORT") + "/api/v1",
            apiAndroidEmulator = "http://10.0.2.2:" + Environment.GetEnvironmentVariable("RG_SIGNED_API_PORT") + "/api/v1",
            storageAndroidEmulator = "http://10.0.2.2:" + Environment.GetEnvironmentVariable("RG_SIGNED_STORAGE_PORT"),
            projectId = project,
            roadId = road,
            routeVersionId = route,
            segmentSetId = set,
            actors = accounts.Where(a => a.Key is "supervisor" or "pm-a" or "crew-a" or "reporter-a").Select(a => new { a.Id, a.Key, a.Email, a.Role }),
            data = "Synthetic owned local fixture. No TEST_ONLY promotion, no external document authenticity claim.",
            appDevice = "App creates/retains its own private key, registers public keys and requests fresh snapshots; no fixture key is an app key.",
            cases,
            smoke = journal.Smoke,
            coverage = (await SendAsync("supervisor", root + "/road-coverage")).Body
        };
        await File.WriteAllTextAsync("/progress/manifest.json", JsonSerializer.Serialize(manifest, Json));
        await File.WriteAllTextAsync("/progress/last-http-checks.json", JsonSerializer.Serialize(checks, Json));
    }
}
