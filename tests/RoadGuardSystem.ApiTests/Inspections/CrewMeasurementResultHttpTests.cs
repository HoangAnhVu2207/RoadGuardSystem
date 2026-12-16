using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories;
using Xunit;
using static RoadGuardSystem.ApiTests.Inspections.CrewCaptureAdmissionHttpTests;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class CrewMeasurementResultHttpTests(AuthenticationSqlServerFixture fixture) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task OneIncompleteMeasurementDoesNotDiscardTheOtherFourOrPermitCompletion()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db);
        var defects = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        var scope = JsonSerializer.Serialize(new
        {
            defects = defects.Select(defectId => new { defectId, code = "POTHOLE", point = new { latitude = 10.77, longitude = 106.701 } }),
            targets = Array.Empty<object>(),
            evidence = Array.Empty<object>(),
            measurementRules = MeasurementRules()
        });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET Kind='MEASURE', WorkScope={scope} WHERE Id={seed.Task};
            """);

        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        using var pm = await LoginAsync(factory, seed.ManagerEmail);
        var ids = defects.Select(_ => Guid.NewGuid()).ToArray();
        var evidence = new CrewResultPhotoInput[defects.Length][];
        for (var i = 0; i < defects.Length; ++i)
            evidence[i] = await Photos(db, seed, ids[i]);
        var complete = new { lengthMm = 500, widthMm = 300, depthMm = 50 };
        var entries = defects.Select((_, index) => Observation(ids[index], evidence[index], defects[index],
            index == 2 ? new { lengthMm = 500, widthMm = 300 } : complete)).ToArray();
        var batchId = Guid.NewGuid();
        var batch = await Batch(crew, seed, batchId, entries);
        var receipts = batch.GetProperty("receipts");
        Assert.Equal(new[] { "ACCEPTED", "ACCEPTED", "REJECTED", "ACCEPTED", "ACCEPTED" },
            receipts.EnumerateArray().Select(r => r.GetProperty("status").GetString()));
        Assert.Equal(ids[2], receipts[2].GetProperty("clientResultId").GetGuid());
        var issue = Assert.Single(receipts[2].GetProperty("issues").EnumerateArray());
        Assert.Equal("measurements", issue.GetProperty("section").GetString());
        Assert.Equal("depthMm", issue.GetProperty("field").GetString());
        Assert.Equal("required", issue.GetProperty("reason").GetString());
        Assert.Equal(batch.GetRawText(), (await Batch(crew, seed, batchId, entries)).GetRawText());

        var path = Path(seed);
        var progress = await crew.GetFromJsonAsync<JsonElement>(path + "/progress");
        Assert.Equal(defects[2], Assert.Single(progress.GetProperty("pendingDefectIds").EnumerateArray()).GetGuid());
        var idsFromProgress = progress.GetProperty("receivedIds").EnumerateArray().Select(r => r.GetGuid()).ToArray();
        Assert.Equal(4, idsFromProgress.Length);
        var pmView = await pm.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(1, pmView.GetProperty("pendingCount").GetInt32());
        var completion = new CrewTaskCompleteInput(seed.Capture.AssignmentId, idsFromProgress, false, null, DateTimeOffset.UtcNow);
        var tag = $"\"{progress.GetProperty("version").GetString()}\"";
        var missing = await Post(crew, path + "/complete", completion, HttpStatusCode.Conflict, tag);
        Assert.Equal("results_missing", missing.GetProperty("code").GetString());

        var resultId = receipts[0].GetProperty("resultId").GetGuid();
        var stored = await db.Database.SqlQuery<string>($"""
            SELECT JSON_VALUE(ResultJson, '$.measurements.volumeM3') AS [Value] FROM dbo.CrewTaskResults WHERE Id={resultId}
            """).SingleAsync();
        Assert.Equal("0.007500000", stored);
        var wrongCode = await Batch(crew, seed, Guid.NewGuid(), new
        {
            clientResultId = ids[2],
            kind = "OBSERVATION",
            defectId = defects[2],
            code = "LONGITUDINAL_CRACK",
            before = evidence[2],
            measurements = new { lengthM = "1", maxOpeningMm = "2" }
        });
        var codeIssue = Assert.Single(wrongCode.GetProperty("receipts")[0].GetProperty("issues").EnumerateArray());
        Assert.Equal("type_mismatch", codeIssue.GetProperty("reason").GetString());
        var repaired = await Batch(crew, seed, Guid.NewGuid(), Observation(ids[2], evidence[2], defects[2], complete));
        Assert.Equal("ACCEPTED", repaired.GetProperty("receipts")[0].GetProperty("status").GetString());
        var updatedProgress = await crew.GetFromJsonAsync<JsonElement>(path + "/progress");
        Assert.Empty(updatedProgress.GetProperty("pendingDefectIds").EnumerateArray());
        var finish = completion with
        {
            FinishedAt = DateTimeOffset.UtcNow,
            ResultIds = updatedProgress.GetProperty("receivedIds").EnumerateArray().Select(row => row.GetGuid()).ToArray()
        };
        var completed = await Post(crew, path + "/complete", finish, HttpStatusCode.OK, tag);
        Assert.Equal("COMPLETED", completed.GetProperty("state").GetString());
    }

    [Fact]
    public async Task AcceptedSnapshotWithoutRulesAllowsLegacyObservation()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db);
        var id = Guid.NewGuid();
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        var batch = await Batch(crew, seed, Guid.NewGuid(), Observation(id, await Photos(db, seed, id)));
        Assert.Equal("ACCEPTED", batch.GetProperty("receipts")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task ReportsFieldErrorsAndAcceptsObservationAboveFastTrackThreshold()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db);
        var rules = JsonSerializer.Serialize(MeasurementRules());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET WorkScope=JSON_MODIFY(WorkScope,'$.measurementRules',JSON_QUERY({rules})) WHERE Id={seed.Task};
            """);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        var cases = new (string Code, object Measurements, string? ErrorField, string? Reason)[]
        {
            ("POTHOLE", new { lengthMm = 500, widthMm = 300, depthMm = 0 }, "depthMm", "positive_required"),
            ("POTHOLE", new { lengthMm = 500, widthMm = 300, depthMm = -2 }, "depthMm", "positive_required"),
            ("POTHOLE", new { lengthMm = 500, widthMm = 300, depthMm = "0.05 m" }, "depthMm", "invalid_format"),
            ("POTHOLE", new { lengthMm = "500", widthMm = 300, depthMm = 50 }, "lengthMm", "invalid_format"),
            ("POTHOLE", new { lengthMm = 500, widthMm = 600, depthMm = 50 }, "lengthMm", "less_than_width"),
            ("POTHOLE", new { lengthMm = 500, widthMm = 300, depthMm = 50, volumeM3 = "0.0076" }, "volumeM3", "volume_mismatch"),
            ("POTHOLE", new { lengthMm = 500, widthMm = 300, depthMm = 50, volumeM3 = "0.0075000000" }, "volumeM3", "invalid_format"),
            ("POTHOLE", new { lengthMm = 500, widthMm = 300, depthMm = 50, volumeM3 = "0.0075" }, null, null),
            ("LONGITUDINAL_CRACK", new { lengthM = "1.2", maxOpeningMm = "3" }, null, null),
            ("LONGITUDINAL_CRACK", new { lengthM = "1.2", maxOpeningMm = "7" }, null, null),
            ("LONGITUDINAL_CRACK", new { lengthM = "1,2", maxOpeningMm = "3" }, "lengthM", "invalid_format"),
            ("OBLIQUE_CRACK", new { lengthM = "1.8", maxOpeningMm = "3.5" }, null, null),
            ("OBLIQUE_CRACK", new { lengthM = "1.8" }, "maxOpeningMm", "required"),
            ("ALLIGATOR_CRACK", new { areaM2 = "2.125" }, null, null),
            ("ALLIGATOR_CRACK", new { lengthMm = 1250, widthMm = 1700 }, "areaM2", "required"),
            ("ALLIGATOR_CRACK", new { areaM2 = "0" }, "areaM2", "invalid_format"),
            ("ALLIGATOR_CRACK", new { areaM2 = 2.125 }, "areaM2", "invalid_format"),
            ("REPAIR_PATCH", new { }, null, null)
        };
        var entries = new List<object>();
        foreach (var (code, measurements, _, _) in cases)
        {
            var id = Guid.NewGuid();
            entries.Add(new
            {
                clientResultId = id,
                kind = "OBSERVATION",
                code,
                localDefectId = Guid.NewGuid(),
                before = await Photos(db, seed, id),
                measurements
            });
        }
        var batch = await Batch(crew, seed, Guid.NewGuid(), entries.ToArray());
        var receipts = batch.GetProperty("receipts");
        for (var i = 0; i < cases.Length; ++i)
        {
            var (_, _, field, reason) = cases[i];
            var receipt = receipts[i];
            Assert.Equal(field is null ? "ACCEPTED" : "REJECTED", receipt.GetProperty("status").GetString());
            if (field is null) continue;

            var issue = Assert.Single(receipt.GetProperty("issues").EnumerateArray());
            Assert.Equal(field, issue.GetProperty("field").GetString());
            Assert.Equal(reason, issue.GetProperty("reason").GetString());
        }
    }

    private static object[] MeasurementRules() =>
    [
        new { code = "POTHOLE", requiredFields = new[] { "lengthMm", "widthMm", "depthMm" },
            units = new { lengthMm = "mm", widthMm = "mm", depthMm = "mm", volumeM3 = "m3" }, ruleVersion = 1 },
        new { code = "LONGITUDINAL_CRACK", requiredFields = new[] { "lengthM", "maxOpeningMm" },
            units = new { lengthM = "m", maxOpeningMm = "mm" }, ruleVersion = 1 },
        new { code = "OBLIQUE_CRACK", requiredFields = new[] { "lengthM", "maxOpeningMm" },
            units = new { lengthM = "m", maxOpeningMm = "mm" }, ruleVersion = 1 },
        new { code = "ALLIGATOR_CRACK", requiredFields = new[] { "areaM2" }, units = new { areaM2 = "m2" }, ruleVersion = 1 },
        new { code = "REPAIR_PATCH", requiredFields = Array.Empty<string>(), units = new { }, ruleVersion = 1 }
    ];
    private static object Observation(Guid id, CrewResultPhotoInput[] before, Guid? defectId = null, object? measurements = null) =>
        new
        {
            clientResultId = id,
            kind = "OBSERVATION",
            defectId,
            localDefectId = defectId is null ? Guid.NewGuid() : (Guid?)null,
            code = "POTHOLE",
            before,
            measurements
        };

    private static async Task<CrewResultPhotoInput[]> Photos(RoadGuardDbContext db, Seed seed, Guid id)
    {
        var photos = new CrewResultPhotoInput[3];
        for (var i = 0; i < photos.Length; ++i)
        {
            photos[i] = await SeedUploadProofAsync(db, seed, seed.Capture with
            {
                ClientResultId = id,
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                Purpose = "BEFORE",
                ChecksumSha256 = new string((char)('1' + i), 64)
            }, UploadSessionStatus.Verified);
        }

        return photos;
    }

    private static string Path(Seed seed) => $"/api/v1/projects/{seed.Project}/crew-tasks/{seed.Task}";

    private static Task<JsonElement> Batch(HttpClient crew, Seed seed, Guid batchId, params object[] entries)
    {
        var capture = seed.Capture;
        return Post(crew, Path(seed) + "/result-batches", new
        {
            capture.AssignmentId,
            capture.DeviceId,
            capture.SnapshotId,
            capture.RevisionId,
            capture.TimeAnchorId,
            batchId,
            entries
        }, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> Post(HttpClient crew, string path, object input, HttpStatusCode expected, string? tag = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        if (tag is not null) request.Headers.Add("If-Match", tag);
        using var response = await crew.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<JsonElement>(body);
    }
}
