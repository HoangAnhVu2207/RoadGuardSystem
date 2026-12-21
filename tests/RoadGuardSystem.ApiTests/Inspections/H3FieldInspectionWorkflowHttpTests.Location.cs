using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class H3FieldInspectionWorkflowHttpTests
{
    [Fact]
    public async Task CrewReadsScopedPhotoReferencesWithoutPromotingSourceGpsToDefectGeometry()
    {
        var pm = await sql.CreateUserAsync($"reference-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"reference-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"reference-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"reference-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var capture = EvidenceCaptureMetadata.Create(DateTimeOffset.UtcNow, EvidenceLocationSource.Capture, 10.75m, 106.25m, 12m);
        var scope = await Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id, capture: capture);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await Login(client, pm.UserName!);
        var root = $"/api/v1/projects/{scope.Project}/field-inspection-tasks";
        using var created = await Post(client, root, new
        {
            defectId = scope.Defect,
            defectVersion = scope.Version,
            sourceKind = "REPORTER",
            routeVersionId = scope.Route,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 4,
            measurementScope = "{}",
            assignedToUserId = crew.Id,
            dueAt = DateTimeOffset.UtcNow.AddDays(1)
        }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var path = root + "/" + (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var pmView = await client.GetAsync(path);
        Assert.False((await pmView.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("locationReferences", out _));
        await Login(client, other.UserName!);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        await Login(client, crew.UserName!);
        await using var db = sql.CreateDbContext();
        var audits = await db.AuditLogs.CountAsync();
        var first = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("defectTarget").ValueKind);
        var refs = first.GetProperty("locationReferences");
        Assert.False(refs.GetProperty("hasMore").GetBoolean());
        var point = Assert.Single(refs.GetProperty("items").EnumerateArray());
        Assert.Equal("REPORT", point.GetProperty("sourceKind").GetString());
        Assert.Equal("CAPTURE", point.GetProperty("source").GetString());
        Assert.Equal("PHOTO_CAPTURE_REFERENCE", point.GetProperty("positionMeaning").GetString());
        Assert.Equal(106.25, point.GetProperty("longitude").GetDouble());
        Assert.Equal(10.75, point.GetProperty("latitude").GetDouble());
        Assert.Equal(12, point.GetProperty("accuracyMeters").GetDouble());
        Assert.True(point.GetProperty("evidenceId").GetGuid() != Guid.Empty);
        Assert.DoesNotContain("contentPath", refs.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("description", refs.GetRawText(), StringComparison.Ordinal);
        var repeated = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(refs.GetProperty("version").GetString(), repeated.GetProperty("locationReferences").GetProperty("version").GetString());
        Assert.Equal(audits, await db.AuditLogs.CountAsync());
        Assert.Null(await db.Defects.Where(x => x.Id == scope.Defect).Select(x => x.Geometry).SingleAsync());

        // Conflicting source coordinates stay separate, not averaged or silently selected.
        var link = await db.Set<HuyDefectSourceLink>().SingleAsync(x => x.DefectId == scope.Defect && x.EndedAt == null);
        var report = await db.Reports.Include(x => x.OriginalEvidence).Include(x => x.Supplements).SingleAsync(x => x.Id == link.SourceId);
        var file = report.OriginalEvidence.Single().FileId;
        report.AddSupplement(Guid.NewGuid(), "another source point", [VerifiedEvidenceReference.Create(Guid.NewGuid(), file,
            "fixture-version", reporter.Id, EvidenceCaptureMetadata.Create(DateTimeOffset.UtcNow, EvidenceLocationSource.Manual, 11m, 107m, 30m))], DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        var changed = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(first.GetProperty("version").GetString(), changed.GetProperty("version").GetString());
        Assert.NotEqual(refs.GetProperty("version").GetString(), changed.GetProperty("locationReferences").GetProperty("version").GetString());
        Assert.Equal(2, changed.GetProperty("locationReferences").GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("defectTarget").ValueKind);

        report.AddSupplement(Guid.NewGuid(), "bounded source list", Enumerable.Range(0, 64)
            .Select(_ => VerifiedEvidenceReference.Create(Guid.NewGuid(), file, "fixture-version", reporter.Id,
                EvidenceCaptureMetadata.Create(capture.CapturedAt, EvidenceLocationSource.Capture, 10.75m, 106.25m, 12m))).ToArray(), DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        var bounded = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(64, bounded.GetProperty("locationReferences").GetProperty("items").GetArrayLength());
        Assert.True(bounded.GetProperty("locationReferences").GetProperty("hasMore").GetBoolean());

        // Ending the source link removes references without changing historical GPS.
        link.EndedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        var unlinked = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Empty(unlinked.GetProperty("locationReferences").GetProperty("items").EnumerateArray());
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ProjectMembers SET Status=2 WHERE ProjectId={scope.Project} AND UserId={crew.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
    }
}
