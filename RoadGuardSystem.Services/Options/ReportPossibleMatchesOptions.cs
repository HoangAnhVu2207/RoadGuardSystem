using System.ComponentModel.DataAnnotations;

namespace RoadGuardSystem.Services.Options;

public sealed class ReportPossibleMatchesOptions
{
    [Range(1, 1000)]
    public int RadiusMeters { get; set; } = 100;
}
