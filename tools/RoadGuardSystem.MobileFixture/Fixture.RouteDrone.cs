using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.DTOs.Devices;
using RoadGuardSystem.DTOs.Surveys;

namespace RoadGuardSystem.MobileFixture;

internal sealed partial class Fixture
{
    private async Task RouteDroneReadbackAsync(string caseSet)
    {
        var name = caseSet + "-drone";
        var source = journal.Smoke[name];
        var dataset = await SendAsync("operator-a", "/api/v1/datasets/" + source.GetProperty("datasetId").GetGuid());
        var gps = dataset.Body.GetProperty("videoGpsChecks");
        Require(gps.GetArrayLength() == 1 && gps[0].GetProperty("status").GetString() == "PENDING",
            "GPS state differs from this no-worker fixture; do not fabricate admission.");
        journal.Smoke[name + ":readback"] = JsonSerializer.SerializeToElement(new
        {
            datasetId = source.GetProperty("datasetId").GetGuid(),
            gpsChecks = gps,
            inference = "BLOCKED_NO_APPROVED_MODEL_RUNTIME",
            sameLineageToAiOrDefect = false
        }, Json);
        await SaveAsync();
    }

    private async Task RouteDroneAsync(string caseSet)
    {
        var name = caseSet + "-drone";
        if (journal.Smoke.ContainsKey(name)) return;
        var packagePath = root + $"/geometry-package?routeVersionId={route}&segmentSetId={set}";
        var package = await SendAsync("pm-a", packagePath);
        var segment = package.Body.GetProperty("segmentSet").GetProperty("segments")[0].GetProperty("id").GetGuid();
        BandScopeDto[] scope = [new(route, set, [segment], "SURFACE")];
        var task = await OnceAsync("pm-a", name + ":task", root + "/survey-tasks",
            new CreateSurveyTaskV2RequestDto(scope, "BASELINE", Actor("operator-a").Id, DateTimeOffset.UtcNow.AddDays(1), null));
        var taskId = task.Body.GetProperty("id").GetGuid(); var taskPath = "/api/v1/survey-tasks/" + taskId;
        await OnceAsync("operator-a", name + ":accept", taskPath + "/accept", new { }, task.ETag, 200);
        var authorized = await SendAsync("operator-a", packagePath);
        Require(authorized.Body.GetProperty("route").GetProperty("geometryHash").GetString() == package.Body.GetProperty("route").GetProperty("geometryHash").GetString(),
            "Assigned Operator received a different route package.");
        await SendAsync("crew-a", packagePath, expected: 403);
        var active = await OnceAsync("supervisor", name + ":active-drone", "/api/v1/drones",
            new CreateDroneDto("ROUTE-" + Id(name).ToString("N"), "Owned synthetic device", "ACTIVE", "route-v1", "Owned fixture registration"));
        var maintained = await OnceAsync("supervisor", name + ":maintenance-drone", "/api/v1/drones",
            new CreateDroneDto("MAINT-" + Id(name).ToString("N"), "Owned synthetic device", "MAINTENANCE", "route-v1", "Negative eligibility fixture"));
        var eligible = await SendAsync("operator-a", taskPath + "/eligible-drones");
        var items = eligible.Body.GetProperty("items").EnumerateArray().ToArray();
        Require(items.Any(x => x.GetProperty("id").GetGuid() == active.Body.GetProperty("id").GetGuid()) &&
            items.All(x => x.GetProperty("id").GetGuid() != maintained.Body.GetProperty("id").GetGuid()), "Registry eligibility ignored current ACTIVE status.");
        var video = await UploadAsync("operator-a", name + ":video", "SURVEY_VIDEO", taskId,
            await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "synthetic-road-v1.mp4")), "video/mp4", "SYNTHETIC-LOCAL-NOT-SURVEYED.mp4");
        var telemetry = await UploadAsync("operator-a", name + ":telemetry", "TELEMETRY", taskId,
            Encoding.UTF8.GetBytes("1\n00:00:00,000 --> 00:00:01,999\nGPS(105.01, 9.95, 0)\n"), "application/x-subrip", "SYNTHETIC-LOCAL.srt");
        var input = new SubmitDatasetRequestDto([video], [telemetry], DateTimeOffset.UtcNow,
            maintained.Body.GetProperty("id").GetGuid(), scope, [new(video, telemetry, 0)]);
        var rejected = await OnceAsync("operator-a", name + ":reject-maintenance", taskPath + "/datasets", input,
            (await SendAsync("operator-a", taskPath)).ETag, 422);
        Require(rejected.Body.GetProperty("code").GetString() == "survey_validation_failed", "Inactive device rejection contract differs.");
        var submitted = await OnceAsync("operator-a", name + ":dataset", taskPath + "/datasets",
            input with { DeviceId = active.Body.GetProperty("id").GetGuid() }, (await SendAsync("operator-a", taskPath)).ETag);
        var dataset = submitted.Body.GetProperty("id").GetGuid();
        Require(await db.SurveyDataVersions.AsNoTracking().AnyAsync(x => x.Id == dataset && x.DeviceId == active.Body.GetProperty("id").GetGuid()),
            "Dataset did not retain its ACTIVE registry source.");
        journal.Smoke.Add(name, JsonSerializer.SerializeToElement(new
        {
            taskId,
            datasetId = dataset,
            videoFileId = video,
            telemetryFileId = telemetry,
            uploads = "VERIFIED_BY_REAL_WORKER",
            sourceBinding = "HTTP_DATASET_SUBMISSION",
            routeVersionId = route,
            segmentSetId = set,
            gpsAndAi = new { state = "BLOCKED", reason = "Owned local profile has AiRealWorker disabled; no approved runtime/model/input for inference. Upload/dataset is not GPS PASSED or AI ingestion evidence." }
        }, Json));
        await SaveAsync();
    }
}
