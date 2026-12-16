using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.BusinessObjects.Inspections;

public readonly record struct CrewResultCoordinate(double Latitude, double Longitude);

public sealed record CrewResultGps(double Latitude, double Longitude, double? AccuracyMeters);

/// <summary>Evidence resolved against stored file and capture records for the requested defect, visit, round, and phase.</summary>
public sealed record CrewResultPhoto(Guid FileId, Guid CaptureOriginId, string ChecksumSha256,
    CrewResultGps? Gps = null, bool MatchesResultScope = true);

public sealed record CrewResultPhotoWarning(Guid FileId, double DistanceMeters);

/// <summary>The reconciled start and exclusive deadline from the assignment and the matched section's warranty.</summary>
public sealed record CrewResultFastTrack(ProjectFastTrackPolicyRevision PinnedRevision, Guid SubmittedRevisionId,
    string Code, ProjectFastTrackMeasurements Measurements, DateTimeOffset PerformedAt, DateTimeOffset StartBefore);

public sealed record CrewResultValidationInput(string Kind,
    IReadOnlyList<CrewResultPhoto> Before, IReadOnlyList<CrewResultPhoto> After, CrewResultGps? Point = null,
    bool IsNewDefect = false, IReadOnlyList<CrewResultCoordinate>? PinnedRoute = null,
    CrewResultCoordinate? NormalTarget = null, CrewResultFastTrack? FastTrack = null);

public sealed record CrewResultValidation(string? ErrorCode, IReadOnlyList<CrewResultPhotoWarning> NormalWarnings,
    ProjectFastTrackEvaluation? FastTrackEvaluation = null);

/// <summary>Validates one field result using verified capture facts and the assignment's pinned route and policy.</summary>
public static class CrewResultRules
{
    private const string IncompletePhotos = "photo_set_incomplete";
    private const string InvalidGps = "gps_invalid";
    private const string InvalidResult = "validation_error";
    private const int MinimumPhotos = 3;
    private const int MaximumPhotos = 5;
    private const double AccuracyLimitMeters = 60;
    private const double RouteLimitMeters = 60;
    private const double NormalWarningMeters = 60;
    private const double NormalRejectMeters = 120;
    private const double EarthRadiusMeters = 6_371_008.8;
    // Allow only for floating-point error when comparing to an inclusive metre boundary.
    private const double DistanceEpsilonMeters = 0.000_000_1;
    private const double VectorEpsilon = 1e-14;

    public static bool IsValidPhotoCount(int count) => count is >= MinimumPhotos and <= MaximumPhotos;

    public static CrewResultValidation Validate(CrewResultValidationInput input)
    {
        var repair = input.Kind is "FAST_TRACK" or "NORMAL";
        if (!repair && (input.Kind is not ("OBSERVATION" or "VERIFICATION") || input.After.Count != 0))
            return new(InvalidResult, []);

        if (!IsValidPhotoCount(input.Before.Count) || (repair && !IsValidPhotoCount(input.After.Count)) ||
            !HasDistinctSources(input.Before.Concat(input.After)))
            return new(IncompletePhotos, []);

        if (input.Before.Any(photo => !ValidGps(photo.Gps)))
            return new(InvalidGps, []);

        var point = input.Point;
        if ((input.Kind is "OBSERVATION" or "FAST_TRACK" || input.IsNewDefect || point is not null) && !ValidGps(point))
            return new(InvalidGps, []);
        if (input.IsNewDefect && (point is null || !WithinPinnedRoute(point, input.PinnedRoute)))
            return new(InvalidGps, []);

        return input.Kind switch
        {
            "NORMAL" => ValidateNormal(input.After, input.NormalTarget),
            "FAST_TRACK" => ValidateFastTrack(input.FastTrack),
            _ => new(null, [])
        };
    }

    private static bool HasDistinctSources(IEnumerable<CrewResultPhoto> photos)
    {
        var files = new HashSet<Guid>();
        var captures = new HashSet<Guid>();
        var checksums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var photo in photos)
        {
            if (!photo.MatchesResultScope || photo.FileId == Guid.Empty || photo.CaptureOriginId == Guid.Empty ||
                photo.ChecksumSha256 is not { Length: 64 } checksum || !checksum.All(char.IsAsciiHexDigit) ||
                !files.Add(photo.FileId) || !captures.Add(photo.CaptureOriginId) || !checksums.Add(checksum))
                return false;
        }

        return true;
    }

    private static CrewResultValidation ValidateNormal(IReadOnlyList<CrewResultPhoto> after, CrewResultCoordinate? target)
    {
        if (target is not { } location || !ValidCoordinate(location.Latitude, location.Longitude))
            return new(InvalidGps, []);

        var targetVector = UnitVector.From(location.Latitude, location.Longitude);
        var warnings = new List<CrewResultPhotoWarning>();
        foreach (var photo in after)
        {
            if (photo.Gps is not { } gps || !ValidGps(gps))
                return new(InvalidGps, []);

            var distance = targetVector.DistanceTo(UnitVector.From(gps.Latitude, gps.Longitude));
            if (Beyond(distance, NormalRejectMeters))
                return new("normal_photo_outside", []);
            if (Beyond(distance, NormalWarningMeters))
                warnings.Add(new(photo.FileId, distance));
        }

        return new(null, warnings);
    }

    private static CrewResultValidation ValidateFastTrack(CrewResultFastTrack? context)
    {
        if (context is null || context.SubmittedRevisionId != context.PinnedRevision.RevisionId)
            return new("policy_mismatch", []);

        var revision = context.PinnedRevision;
        if (context.PerformedAt < revision.EffectiveAt || context.PerformedAt >= context.StartBefore ||
            (revision.ValidUntil is { } validUntil && context.PerformedAt >= validUntil))
            return new(InvalidResult, []);

        var evaluation = ProjectFastTrackPolicyRules.Evaluate(revision, context.Code, context.Measurements);
        return new(evaluation.Eligible ? null : InvalidResult, [], evaluation);
    }

    private static bool ValidGps(CrewResultGps? gps) =>
        gps is { AccuracyMeters: >= 0 and <= AccuracyLimitMeters } && ValidCoordinate(gps.Latitude, gps.Longitude);

    private static bool ValidCoordinate(double latitude, double longitude) =>
        latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;

    private static bool Beyond(double distanceMeters, double limitMeters) =>
        distanceMeters - limitMeters > DistanceEpsilonMeters;

    public readonly record struct RouteAssessment(double? DistanceMeters, bool InsideEnds, bool GpsValid)
    {
        public bool Eligible => GpsValid && InsideEnds && DistanceMeters is double distance && !Beyond(distance, RouteLimitMeters);
    }

    public static bool WithinEvidencePoint(CrewResultGps gps, CrewResultCoordinate anchor)
    {
        if (!ValidGps(gps) || !ValidCoordinate(anchor.Latitude, anchor.Longitude)) return false;
        var distance = UnitVector.From(gps.Latitude, gps.Longitude).DistanceTo(UnitVector.From(anchor.Latitude, anchor.Longitude));
        return !Beyond(distance, RouteLimitMeters);
    }

    public static bool WithinPinnedRoute(CrewResultGps gps, IReadOnlyList<CrewResultCoordinate>? route)
        => AssessPinnedRoute(gps, route).Eligible;

    public static RouteAssessment AssessPinnedRoute(CrewResultGps gps, IReadOnlyList<CrewResultCoordinate>? route)
    {
        var gpsValid = ValidGps(gps);
        if (!ValidCoordinate(gps.Latitude, gps.Longitude) || route is not { Count: >= 2 } ||
            route.Any(point => !ValidCoordinate(point.Latitude, point.Longitude)))
            return new(null, false, gpsValid);

        var point = UnitVector.From(gps.Latitude, gps.Longitude);
        var start = UnitVector.From(route[0].Latitude, route[0].Longitude);
        var insideFirstCut = false;
        var insideFinalCut = false;
        var nearestMeters = double.PositiveInfinity;
        for (var index = 1; index < route.Count; index++)
        {
            var end = UnitVector.From(route[index].Latitude, route[index].Longitude);
            var cross = start.Cross(end);
            var magnitude = cross.Magnitude;
            if (magnitude < VectorEpsilon)
            {
                if (start.Dot(end) < 0)
                    return new(null, false, gpsValid); // An antipodal pair has no unique route segment.
                continue; // A repeated vertex has no direction for the endpoint cut.
            }

            // The normal identifies the segment's great circle. Its cross products with the endpoints
            // point along the segment and define the two perpendicular cross-section planes.
            var normal = cross.Scale(1 / magnitude);
            var insideStartCut = point.Dot(normal.Cross(start)) >= -VectorEpsilon;
            if (double.IsPositiveInfinity(nearestMeters))
                insideFirstCut = insideStartCut;

            insideFinalCut = point.Dot(end.Cross(normal)) >= -VectorEpsilon;
            var distance = insideStartCut && insideFinalCut
                ? EarthRadiusMeters * Math.Asin(Math.Clamp(Math.Abs(point.Dot(normal)), 0, 1))
                : Math.Min(point.DistanceTo(start), point.DistanceTo(end));

            nearestMeters = Math.Min(nearestMeters, distance);
            start = end;
        }

        return new(double.IsFinite(nearestMeters) ? nearestMeters : null, insideFirstCut && insideFinalCut, gpsValid);
    }

    private readonly record struct UnitVector(double X, double Y, double Z)
    {
        private const double RadiansPerDegree = Math.PI / 180;

        public double Magnitude => Math.Sqrt(Dot(this));

        public static UnitVector From(double latitude, double longitude)
        {
            var (sinLatitude, cosLatitude) = Math.SinCos(latitude * RadiansPerDegree);
            var (sinLongitude, cosLongitude) = Math.SinCos(longitude * RadiansPerDegree);
            return new(cosLatitude * cosLongitude, cosLatitude * sinLongitude, sinLatitude);
        }

        public UnitVector Cross(UnitVector other) =>
            new(Y * other.Z - Z * other.Y, Z * other.X - X * other.Z, X * other.Y - Y * other.X);

        public double Dot(UnitVector other) => X * other.X + Y * other.Y + Z * other.Z;

        public UnitVector Scale(double multiplier) => new(X * multiplier, Y * multiplier, Z * multiplier);

        public double DistanceTo(UnitVector other) =>
            EarthRadiusMeters * Math.Atan2(Cross(other).Magnitude, Dot(other));
    }
}
