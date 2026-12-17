using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports;

public sealed record ReporterSupplementRequestedFact(Guid RequestId, Guid ReportId, string State, string Version);
public sealed record OpenSupplementFact(Guid RequestId, string ReasonCode, string Message);
public sealed record PublicRepairItemFact(string PublicRef, string Status);
public sealed record OwnReportProgressFact(Guid ReportId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] OpenSupplementFact? SupplementRequest,
    int Completed, int Total, IReadOnlyList<PublicRepairItemFact> Items, bool Complete,
    string PublicStatus = "PROCESSING", IReadOnlyList<Guid>? AfterPhotoIds = null, string? ReportCode = null);
