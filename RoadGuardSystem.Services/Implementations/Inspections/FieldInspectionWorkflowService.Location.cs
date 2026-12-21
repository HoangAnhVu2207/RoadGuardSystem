using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Processing;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Processing.Worker;

namespace RoadGuardSystem.Services.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowService
{
    private static readonly JsonSerializerOptions LocationJson = new(JsonSerializerDefaults.Web);
    private const int MaximumLocationPoints = 64;

    private async Task<FieldWorkflowResult> WithLocationReferencesAsync(FieldWorkflowCommand command, FieldTaskViewFact task,
        FieldWorkflowResultFact result, Func<CancellationToken, Task<bool>> authorized, CancellationToken ct)
    {
        var points = new List<FieldTaskLocationReferenceFact>();
        string? unavailable = null;
        var sourceCommand = command with { Action = "location-sources" };
        var sourceResult = await repository.ExecuteAsync(sourceCommand, authorized, ct);
        if (sourceResult.Status != 200) return sourceResult;
        var page = sourceResult.Value as DefectSourcePage;
        if (page is null) unavailable = "source_not_ready";
        if (page is not null)
        {
            foreach (var item in page.Items)
            {
                foreach (var evidence in item.Evidence ?? [])
                    if (evidence.Gps is { } gps && ValidLocation(gps))
                        points.Add(new(item.SourceKind, item.SourceId, evidence.EvidenceId, evidence.FileId,
                            gps.Source, "PHOTO_CAPTURE_REFERENCE", gps.Longitude!.Value, gps.Latitude!.Value,
                            gps.AccuracyMeters, evidence.CapturedAt, evidence.TimestampMs));
                if (item.DetectionId is not Guid detection || item.Mode != "REAL") continue;
                if (realAi is null || telemetry is null) { unavailable = "location_source_unavailable"; continue; }
                try
                {
                    var captured = await realAi.ReadAsync(task.ProjectId, detection, ct);
                    if (captured is null) { unavailable = "source_not_ready"; continue; }
                    var facts = RealAiCandidateFactsReader.Validate(captured, task.ProjectId, detection);
                    // A source pinned to another route cannot become this task's reference.
                    if (facts.RouteVersionId != task.RouteVersionId)
                    { unavailable = "source_not_ready"; continue; }
                    var track = await telemetry.ReadCandidateReferenceAsync(captured, task.ProjectId, detection, ct);
                    var refreshed = await realAi.ReadAsync(task.ProjectId, detection, ct);
                    if (refreshed is null || RealAiCandidateFactsReader.Validate(refreshed, task.ProjectId, detection).SourceVersion != facts.SourceVersion)
                        return new(409, "concurrency_conflict");
                    if (AiVideoTelemetry.At(track.Intervals, facts.TimestampMs) is { } at)
                        points.Add(new(item.SourceKind, item.SourceId, null, facts.FrameFileId,
                            "DRONE_REFERENCE_" + track.Status, "DRONE_REFERENCE_NOT_GROUND_LOCATION",
                            (double)at.Longitude, (double)at.Latitude, null, null, facts.TimestampMs, facts.SourceVersion));
                }
                catch (Exception ex) when (ex is AiRequestException or FileStorageException or JsonException or
                    InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
                { unavailable = "location_source_unavailable"; }
            }
        }
        // Artifact/telemetry reads may await external storage. Recheck source links and
        // the current actor/project/assignment before exposing even minimal references.
        var current = await repository.ExecuteAsync(sourceCommand, authorized, ct);
        if (current.Status != 200) return current;
        if (LocationHash(page) != LocationHash(current.Value)) return new(409, "concurrency_conflict");
        var latest = await repository.ExecuteAsync(command, authorized, ct);
        if (latest is not { Status: 200, Value: FieldTaskViewFact fresh }) return latest;
        if (fresh.Version != task.Version || fresh.AssignmentId != task.AssignmentId || fresh.DefectId != task.DefectId)
            return new(409, "concurrency_conflict");
        var items = points.Distinct().OrderBy(x => x.SourceKind, StringComparer.Ordinal).ThenBy(x => x.SourceId)
            .ThenBy(x => x.EvidenceId).ThenBy(x => x.FileId).Take(MaximumLocationPoints).ToArray();
        var hasMore = page?.NextCursor is not null || points.Count > MaximumLocationPoints;
        var version = LocationHash(new
        {
            task.ProjectId,
            task.Id,
            task.DefectId,
            task.AssignmentId,
            task.Version,
            target = fresh.DefectTarget,
            items,
            hasMore,
            unavailable
        });
        return result with { Value = fresh with { LocationReferences = new(items, hasMore, version, unavailable) } };
    }

    private static bool ValidLocation(SourceGps gps) =>
        gps.Source is not ("UNKNOWN" or "Unknown") && gps.Longitude is double lon && double.IsFinite(lon) && lon is >= -180 and <= 180 &&
        gps.Latitude is double lat && double.IsFinite(lat) && lat is >= -90 and <= 90 &&
        (gps.AccuracyMeters is null || double.IsFinite(gps.AccuracyMeters.Value) && gps.AccuracyMeters.Value >= 0);

    private static string LocationHash(object? value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, LocationJson)))).ToLowerInvariant();
}
