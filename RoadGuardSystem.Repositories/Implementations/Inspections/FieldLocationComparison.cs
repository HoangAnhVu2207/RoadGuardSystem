using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

internal static class FieldLocationComparison
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal sealed record Capture(double Longitude, double Latitude, string Source, string? SampleId = null,
        Guid? CaptureOriginId = null, DateTimeOffset? CapturedAt = null, DateTimeOffset? GpsAcquiredAt = null,
        string? GpsSource = null);

    internal const double ThresholdMeters = 100;

    internal static string Classify(double meters)
        => meters >= ThresholdMeters ? "OUTSIDE_THRESHOLD" : "WITHIN_THRESHOLD";

    internal static FieldLocationComparisonFact Unavailable(string reason)
        => new("NOT_COMPARABLE", reason, ThresholdMeters);

    internal static IEnumerable<Capture> MeasurementCaptures(FieldSubmissionInputFact input)
    {
        foreach (var sample in input.Measurements ?? [])
            if (IsWgs84(sample.Longitude, sample.Latitude))
                yield return new(sample.Longitude!.Value, sample.Latitude!.Value, "MEASUREMENT_GPS", sample.SampleId);

        if (input.LocationProof is { Kind: "GPS_CAPTURE", Checklist: null, ObservedSlabId: null, ObservedSegmentId: null } proof &&
            IsWgs84(proof.Longitude, proof.Latitude))
            yield return new(proof.Longitude!.Value, proof.Latitude!.Value, "GPS_CAPTURE");
    }

    internal static Capture? RepairCapture(FieldEvidenceDeclarationFact evidence, bool verified,
        DateTimeOffset finish, DateTimeOffset received)
    {
        if (!verified || evidence.Purpose != "AFTER" || evidence.AttemptChecklist != "POST_REPAIR_CAPTURE" ||
            evidence.CapturedAt is not { } captured || captured < finish || captured > received ||
            evidence.Coordinates is not { AcquiredAt: { } acquired } gps || acquired < finish || acquired > captured ||
            gps.Source is "UNKNOWN" or "Unknown" ||
            !IsWgs84(gps.Longitude, gps.Latitude))
            return null;

        return new(gps.Longitude!.Value, gps.Latitude!.Value, "AFTER_EVIDENCE_GPS",
            CaptureOriginId: evidence.CaptureOriginId, CapturedAt: captured, GpsAcquiredAt: acquired, GpsSource: gps.Source);
    }

    internal static async Task<FieldLocationComparisonFact> CompareAsync(RoadGuardDbContext db,
        FieldInspectionAssignment assignment, IReadOnlyList<Capture> captures, string? timeBasis,
        CancellationToken token)
    {
        if (assignment.TargetLongitude is not double longitude || assignment.TargetLatitude is not double latitude)
            return Unavailable("ASSIGNMENT_TARGET_UNAVAILABLE");
        if (captures.Count == 0)
            return Unavailable("FIELD_GPS_UNAVAILABLE");

        var candidates = JsonSerializer.Serialize(captures.Select((capture, index) =>
            new { index, capture.Longitude, capture.Latitude }), Json);
        var farthest = await db.Database.SqlQuery<DistanceRow>($"""
            SELECT TOP (1) c.[CaptureIndex],
                geography::Point({latitude}, {longitude}, 4326).STDistance(geography::Point(c.[Latitude], c.[Longitude], 4326)) AS [Meters]
            FROM OPENJSON({candidates}) WITH ([CaptureIndex] int '$.index', [Longitude] float '$.longitude', [Latitude] float '$.latitude') c
            ORDER BY [Meters] DESC, c.[CaptureIndex]
            """).SingleAsync(token);
        var source = captures[farthest.CaptureIndex];
        return new(Classify(farthest.Meters), null, ThresholdMeters, farthest.Meters, source.Source,
            source.SampleId, source.CaptureOriginId, source.CapturedAt, source.GpsAcquiredAt, source.GpsSource, timeBasis);
    }

    internal static FieldLocationComparisonFact? Read(FieldInspectionSubmission submission)
        => submission.LocationComparisonJson is { } value ? JsonSerializer.Deserialize<FieldLocationComparisonFact>(value, Json) : null;

    internal static string? WarningBody(FieldInspectionSubmission? submission, bool repair)
    {
        if (submission is null || Read(submission) is not { Status: "OUTSIDE_THRESHOLD", DistanceMeters: { } meters } warning)
            return null;

        var distance = meters.ToString("0.##", CultureInfo.InvariantCulture);
        var source = warning.Source switch
        {
            "MEASUREMENT_GPS" => "GPS của số đo",
            "GPS_CAPTURE" => "GPS ghi tại hiện trường",
            _ => "GPS của ảnh sau sửa"
        };
        var context = repair ? "Hồ sơ sửa chữa" : "Hồ sơ đo đạc";
        return $"{context} lệch {distance} m so với vị trí giao theo {source}. Mở hồ sơ để kiểm tra.";
    }

    private static bool IsWgs84(double? longitude, double? latitude)
        => longitude is >= -180 and <= 180 && latitude is >= -90 and <= 90;

    private sealed record DistanceRow(int CaptureIndex, double Meters);
}
