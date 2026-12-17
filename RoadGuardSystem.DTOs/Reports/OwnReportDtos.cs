using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Reports;

public sealed record OwnReportEvidenceDto(Guid Id, Guid FileId, string FileVersion, Guid? SupplementId,
    DateTimeOffset? CapturedAt, string LocationSource, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReportEvidenceLocationDto? Location)
{
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportEvidenceFact?(OwnReportEvidenceDto? value)
        => value is null ? null! : new(value.Id, value.FileId, value.FileVersion, value.SupplementId, value.CapturedAt, value.LocationSource, (global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.ReportEvidenceLocationFact?)value.Location);
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator OwnReportEvidenceDto?(global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportEvidenceFact? value)
        => value is null ? null! : new(value.Id, value.FileId, value.FileVersion, value.SupplementId, value.CapturedAt, value.LocationSource, (global::RoadGuardSystem.DTOs.Reports.ReportEvidenceLocationDto?)value.Location);
}
public sealed record OwnReportSupplementDto(Guid Id, string Description, DateTimeOffset CreatedAt)
{
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportSupplementFact?(OwnReportSupplementDto? value)
        => value is null ? null! : new(value.Id, value.Description, value.CreatedAt);
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator OwnReportSupplementDto?(global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportSupplementFact? value)
        => value is null ? null! : new(value.Id, value.Description, value.CreatedAt);
}
public sealed record OwnReportUpdateDto(Guid Id, string Summary, DateTimeOffset PublishedAt, IReadOnlyList<Guid> EvidenceIds)
{
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportUpdateFact?(OwnReportUpdateDto? value)
        => value is null ? null! : new(value.Id, value.Summary, value.PublishedAt, value.EvidenceIds);
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator OwnReportUpdateDto?(global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportUpdateFact? value)
        => value is null ? null! : new(value.Id, value.Summary, value.PublishedAt, value.EvidenceIds);
}
public sealed record OwnReportDto(Guid Id, string Description, DateTimeOffset CreatedAt, string Version,
    IReadOnlyList<OwnReportEvidenceDto> Evidence, string RoutingStatus,
    IReadOnlyList<OwnReportUpdateDto> PublicUpdates, IReadOnlyList<OwnReportSupplementDto> Supplements,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] OwnReportRepairProgressDto? RepairProgress = null,
    string PublicStatus = "PROCESSING", IReadOnlyList<Guid>? AfterPhotoIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReportCode = null)
{
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportFact?(OwnReportDto? value)
        => value is null ? null! : new(value.Id, value.Description, value.CreatedAt, value.Version, value.Evidence?.Select(item => (global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportEvidenceFact)item).ToArray()!, value.RoutingStatus, value.PublicUpdates?.Select(item => (global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportUpdateFact)item).ToArray()!, value.Supplements?.Select(item => (global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportSupplementFact)item).ToArray()!,
            value.RepairProgress is { } progress ? new(progress.Status, progress.PublishedAt) : null, value.PublicStatus, value.AfterPhotoIds, value.ReportCode);
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator OwnReportDto?(global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportFact? value)
        => value is null ? null! : new(value.Id, value.Description, value.CreatedAt, value.Version, value.Evidence?.Select(item => (global::RoadGuardSystem.DTOs.Reports.OwnReportEvidenceDto)item).ToArray()!, value.RoutingStatus, value.PublicUpdates?.Select(item => (global::RoadGuardSystem.DTOs.Reports.OwnReportUpdateDto)item).ToArray()!, value.Supplements?.Select(item => (global::RoadGuardSystem.DTOs.Reports.OwnReportSupplementDto)item).ToArray()!,
            value.RepairProgress is { } progress ? new(progress.Status, progress.PublishedAt) : null, value.PublicStatus, value.AfterPhotoIds, value.ReportCode);
}
public sealed record OwnReportRepairProgressDto(string Status, DateTimeOffset PublishedAt);

public sealed record OwnReportPageDto(IReadOnlyList<OwnReportDto> Items, string? NextCursor)
{
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportPageFact?(OwnReportPageDto? value)
        => value is null ? null! : new(value.Items?.Select(item => (global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportFact)item).ToArray()!, value.NextCursor);
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator OwnReportPageDto?(global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports.OwnReportPageFact? value)
        => value is null ? null! : new(value.Items?.Select(item => (global::RoadGuardSystem.DTOs.Reports.OwnReportDto)item).ToArray()!, value.NextCursor);
}
