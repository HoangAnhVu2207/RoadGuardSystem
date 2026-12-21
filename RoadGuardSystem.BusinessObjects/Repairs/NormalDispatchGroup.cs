namespace RoadGuardSystem.BusinessObjects.Repairs;

// Coordination metadata attested by SUP against a specific approved plan and accepted FIELD source.
// It neither changes the plan nor replaces the source measurement.
public sealed record NormalGroupingContext(Guid Id, Guid ProjectId, Guid PackageId, Guid ItemId, Guid DefectId,
    long Revision, Guid PhysicalRoadId, Guid RouteVersionId, Guid? SourceSubmissionId, string SourceHash,
    decimal ChainageMeters, string RoadPart, string MethodCode, string ApprovedPlanHash, bool IsUrgent,
    Guid DeclaredBy, DateTimeOffset DeclaredAt,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? MeasuredSourceId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? MeasuredSourceVersion = null);

public sealed class NormalDispatchGroup
{
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public string Name { get; private set; } = "";
    public string State { get; private set; } = "PLANNED";
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string? ClosureReason { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    private NormalDispatchGroup() { }
    public static NormalDispatchGroup Create(Guid id, Guid project, string name, Guid actor, DateTimeOffset at)
    {
        RepairGuards.Id(id); RepairGuards.Id(project); RepairGuards.Id(actor);
        return new() { Id = id, ProjectId = project, Name = RepairGuards.Text(name), CreatedBy = actor, CreatedAt = RepairGuards.Time(at) };
    }
    public void Close(bool completed, string reason, DateTimeOffset at)
    {
        if (State != "PLANNED") throw new InvalidOperationException("Closed coordination history cannot be rewritten.");
        var now = RepairGuards.Time(at); var text = RepairGuards.Text(reason);
        if (now < CreatedAt) throw new InvalidOperationException("A group cannot close before its creation.");
        State = completed ? "COMPLETED" : "CANCELLED"; ClosureReason = text; ClosedAt = now;
    }
}

public sealed class NormalDispatchGroupMember
{
    public Guid GroupId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid ContextId { get; private set; }
    public Guid PackageId { get; private set; }
    public Guid ItemId { get; private set; }
    public Guid DefectId { get; private set; }
    public bool ActiveReservation { get; private set; } = true;
    private NormalDispatchGroupMember() { }
    public static NormalDispatchGroupMember Capture(NormalDispatchGroup group, NormalGroupingContext context)
    {
        ArgumentNullException.ThrowIfNull(group); ArgumentNullException.ThrowIfNull(context);
        if (group.ProjectId != context.ProjectId) throw new ArgumentException("A group cannot cross project scope.");
        return new()
        {
            GroupId = group.Id,
            ProjectId = group.ProjectId,
            ContextId = context.Id,
            PackageId = context.PackageId,
            ItemId = context.ItemId,
            DefectId = context.DefectId
        };
    }
    public void Release() => ActiveReservation = false;
}

public sealed record NormalGroupDispatchIntent(Guid Id, Guid GroupId, Guid ProjectId, Guid RequestedBy,
    Guid CrewId, DateTimeOffset RequestedAt, string RequestJson);
public sealed class NormalGroupDispatchStep
{
    public Guid IntentId { get; private set; }
    public Guid ItemId { get; private set; }
    public string State { get; private set; } = "PENDING";
    public string? Code { get; private set; }
    public DateTimeOffset? ObservedAt { get; private set; }
    private NormalGroupDispatchStep() { }
    public static NormalGroupDispatchStep Pending(Guid intent, Guid item) => new() { IntentId = intent, ItemId = item };
    public void Observe(bool committed, string? code, DateTimeOffset at)
    { State = committed ? "COMMITTED" : "BLOCKED"; Code = code; ObservedAt = at; }
}
