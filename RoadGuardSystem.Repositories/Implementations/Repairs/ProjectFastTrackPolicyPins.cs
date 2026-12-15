using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

/// <summary>
/// Transaction seam for B2 server workflows. Authenticate and authorize the assignment before calling.
/// Persist the task and its pin in the same transaction. Release after final synchronization or terminal cancellation.
/// </summary>
public static class ProjectFastTrackPolicyPins
{
    public sealed record PinResult(string? Code, ProjectFastTrackPolicyRevision? Revision = null);

    private sealed class PinRow
    {
        public Guid RevisionId { get; set; }
        public DateTimeOffset AssignedAt { get; set; }
        public DateTimeOffset? ReleasedAt { get; set; }
    }

    public static async Task<PinResult> AssignAsync(RoadGuardDbContext db, Guid project, Guid task,
        Guid expectedRevision, DateTimeOffset assignedAt, CancellationToken token)
    {
        if (project == Guid.Empty || task == Guid.Empty || expectedRevision == Guid.Empty || assignedAt == default)
            throw new ArgumentException("Project, task, expected policy revision and assignment time are required.");
        if (!await LockProjectAsync(db, project, token)) return new("not_found");
        if (!await ProjectFastTrackPolicySql.HasSchemaAsync(db, token)) return new("service_unavailable");

        var previous = await ReadPinAsync(db, project, task, token);
        if (previous is not null)
        {
            if (previous.RevisionId != expectedRevision || previous.ReleasedAt is not null)
                return new("stale_policy");
            // An offer transfer preserves the revision and first assignment date.
            return new(null, await ReadRevisionAsync(db, project, previous.RevisionId, token));
        }

        var state = await ProjectFastTrackPolicySql.StateAsync(db, project, assignedAt, token);
        if (state.Policy is null) return new("policy_incomplete");
        if (state.Policy.RevisionId != expectedRevision) return new("stale_policy");

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.ProjectFastTrackPolicyPins (TaskId, ProjectId, RevisionId, AssignedAt)
            VALUES ({task}, {project}, {expectedRevision}, {assignedAt})
            """, token);
        return new(null, state.Policy);
    }

    public static async Task<ProjectFastTrackPolicyRevision?> ReadAsync(RoadGuardDbContext db, Guid project, Guid task,
        CancellationToken token)
    {
        var pin = await ReadPinAsync(db, project, task, token);
        return pin is null ? null : await ReadRevisionAsync(db, project, pin.RevisionId, token);
    }

    public static async Task<bool> ReleaseAsync(RoadGuardDbContext db, Guid project, Guid task, DateTimeOffset releasedAt,
        CancellationToken token)
    {
        if (!await LockProjectAsync(db, project, token)) return false;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.ProjectFastTrackPolicyPins SET ReleasedAt = {releasedAt}
            WHERE ProjectId = {project} AND TaskId = {task} AND ReleasedAt IS NULL AND AssignedAt <= {releasedAt}
            """, token) == 1;
    }

    private static Task<PinRow?> ReadPinAsync(RoadGuardDbContext db, Guid project, Guid task, CancellationToken token) =>
        db.Database.SqlQuery<PinRow>($"""
            SELECT RevisionId, AssignedAt, ReleasedAt FROM dbo.ProjectFastTrackPolicyPins
            WHERE ProjectId = {project} AND TaskId = {task}
            """).SingleOrDefaultAsync(token);

    private static async Task<ProjectFastTrackPolicyRevision> ReadRevisionAsync(RoadGuardDbContext db, Guid project, Guid id,
        CancellationToken token)
    {
        var revision = await ProjectFastTrackPolicySql.RevisionAsync(db, project, id, token)
            ?? throw new InvalidOperationException("Pinned policy revision is missing.");
        return await ProjectFastTrackPolicySql.ViewAsync(db, revision, token);
    }

    private static async Task<bool> LockProjectAsync(RoadGuardDbContext db, Guid project, CancellationToken token)
    {
        if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Policy pin writes require the assignment's serializable transaction.");
        // Same Projects row and lock modes as Anh02ReceiptAuthority.
        return await db.Projects.FromSqlInterpolated($"""
            SELECT * FROM dbo.Projects WITH (UPDLOCK, HOLDLOCK) WHERE Id = {project}
            """).AsNoTracking().SingleOrDefaultAsync(token) is not null;
    }
}

