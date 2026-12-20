namespace RoadGuardSystem.BusinessObjects.Inspections;

public enum DefectGroupStatus { Active = 1, Closed = 2 }

public sealed class DefectGroup
{
    private DefectGroup() { }
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public string DisplayName { get; private set; } = string.Empty;
    public DefectGroupStatus Status { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public long Revision { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public static DefectGroup Create(Guid id, Guid project, string name, Guid actor, DateTimeOffset now)
    {
        if (id == Guid.Empty || project == Guid.Empty || actor == Guid.Empty ||
            string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200) throw new ArgumentException("Invalid group.");
        return new()
        {
            Id = id,
            ProjectId = project,
            DisplayName = name.Trim(),
            Status = DefectGroupStatus.Active,
            CreatedBy = actor,
            CreatedAt = now,
            Revision = 1
        };
    }
    public void Touch()
    {
        if (Status != DefectGroupStatus.Active) throw new InvalidOperationException("Group is closed.");
        Revision++;
    }
    public void Close(DateTimeOffset now) { Touch(); Status = DefectGroupStatus.Closed; ClosedAt = now; }
}
public sealed class DefectGroupMember
{
    private DefectGroupMember() { }
    public Guid Id { get; private set; }
    public Guid GroupId { get; private set; }
    public Guid DefectId { get; private set; }
    public string DefectVersionAtAdd { get; private set; } = string.Empty;
    public Guid AddedBy { get; private set; }
    public DateTimeOffset AddedAt { get; private set; }
    public DateTimeOffset? RemovedAt { get; private set; }
    public string? RemovalReason { get; private set; }
    public static DefectGroupMember Create(Guid id, Guid group, Guid defect, string version, Guid actor, DateTimeOffset now)
    {
        if (new[] { id, group, defect, actor }.Contains(Guid.Empty) || string.IsNullOrWhiteSpace(version) || version.Length > 200)
            throw new ArgumentException("Invalid member.");
        return new() { Id = id, GroupId = group, DefectId = defect, DefectVersionAtAdd = version, AddedBy = actor, AddedAt = now };
    }
    public void Remove(string reason, DateTimeOffset now)
    {
        if (RemovedAt is not null || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 2000)
            throw new ArgumentException("Invalid removal.");
        RemovedAt = now; RemovalReason = reason.Trim();
    }
}
// Dispatch is atomic. Persisted batches/items are immutable; progress is read from FIELD, never copied here.
public sealed class MeasurementBatch
{
    private MeasurementBatch() { }
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid GroupId { get; private set; }
    public Guid? ParentBatchId { get; private set; }
    public Guid AssignedCrewId { get; private set; }
    public DateTimeOffset DueAt { get; private set; }
    public string? Instructions { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public static MeasurementBatch Create(Guid id, Guid project, Guid group, Guid crew, DateTimeOffset due,
        string? instructions, Guid actor, DateTimeOffset now, Guid? parent)
    {
        if (new[] { id, project, group, crew, actor }.Contains(Guid.Empty) || parent == Guid.Empty ||
            due <= now || instructions?.Length > 2000) throw new ArgumentException("Invalid batch.");
        return new()
        {
            Id = id,
            ProjectId = project,
            GroupId = group,
            ParentBatchId = parent,
            AssignedCrewId = crew,
            DueAt = due,
            Instructions = instructions,
            CreatedBy = actor,
            CreatedAt = now
        };
    }
}
public sealed class MeasurementBatchItem
{
    private MeasurementBatchItem() { }
    public Guid Id { get; private set; }
    public Guid BatchId { get; private set; }
    public Guid DefectId { get; private set; }
    public Guid FieldTaskId { get; private set; }
    public string DefectVersionAtDispatch { get; private set; } = string.Empty;
    public static MeasurementBatchItem Create(Guid id, Guid batch, Guid defect, string version, Guid task)
    {
        if (new[] { id, batch, defect, task }.Contains(Guid.Empty) || string.IsNullOrWhiteSpace(version) || version.Length > 200)
            throw new ArgumentException("Invalid batch item.");
        return new() { Id = id, BatchId = batch, DefectId = defect, FieldTaskId = task, DefectVersionAtDispatch = version };
    }
}
public sealed class DefectGroupHistory
{
    private DefectGroupHistory() { }
    public Guid Id { get; private set; }
    public Guid GroupId { get; private set; }
    public Guid? BatchId { get; private set; }
    public Guid ActorId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string PayloadJson { get; private set; } = "{}";
    public DateTimeOffset OccurredAt { get; private set; }
    public static DefectGroupHistory Create(Guid group, Guid? batch, Guid actor, string action, string payload, DateTimeOffset now)
    {
        if (group == Guid.Empty || actor == Guid.Empty || batch == Guid.Empty ||
            string.IsNullOrWhiteSpace(action) || action.Length > 100 || payload.Length > 16000)
            throw new ArgumentException("Invalid history.");
        return new()
        {
            Id = Guid.NewGuid(),
            GroupId = group,
            BatchId = batch,
            ActorId = actor,
            Action = action,
            PayloadJson = payload,
            OccurredAt = now
        };
    }
}
