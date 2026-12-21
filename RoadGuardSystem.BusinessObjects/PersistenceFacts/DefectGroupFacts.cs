namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;

public sealed record DefectGroupCreateInputFact(string DisplayName, IReadOnlyList<DefectGroupMemberInputFact> Defects);
public sealed record DefectGroupMemberInputFact(Guid DefectId, string DefectVersion);
public sealed record DefectGroupMembersInputFact(IReadOnlyList<DefectGroupMemberInputFact> Defects);
public sealed record DefectGroupReasonInputFact(string Reason);
public sealed record MeasurementBatchInputFact(Guid AssignedToUserId, DateTimeOffset DueAt,
    string? Instructions, IReadOnlyList<MeasurementBatchPointInputFact> Items, Guid? ParentBatchId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? MeasurementExecutionMode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? PolicySetRevisionId = null);
public sealed record MeasurementBatchPointInputFact(Guid DefectId, string DefectVersion, Guid? SurveyId,
    string SourceKind, Guid RouteVersionId, Guid? SegmentSetId, Guid? LayoutRevisionId, string? SlabId,
    string Purpose, byte RequiredMeasurementType, string MeasurementScope, string? Instructions,
    Guid? MapPublicationId = null, Guid? CrsProfileRevisionId = null, Guid? FieldDiscoveryId = null)
{
    public FieldTaskCreateInputFact ToField(MeasurementBatchInputFact batch) => new(DefectId, DefectVersion,
        SurveyId, SourceKind, RouteVersionId, SegmentSetId, LayoutRevisionId, SlabId, Purpose,
        RequiredMeasurementType, MeasurementScope, Instructions ?? batch.Instructions,
        batch.AssignedToUserId, batch.DueAt, MapPublicationId, CrsProfileRevisionId, FieldDiscoveryId, batch.MeasurementExecutionMode, batch.PolicySetRevisionId);
}
public sealed record DefectGroupListInputFact(Guid? AfterId, int Limit, Guid? GroupId = null);
public sealed record DefectGroupResultFact(int Status, string? Code = null, object? Value = null,
    string? Version = null, bool Replayed = false);
