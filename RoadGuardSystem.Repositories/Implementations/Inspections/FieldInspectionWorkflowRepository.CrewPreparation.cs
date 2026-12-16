using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Processing.Worker;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class CrewEvidenceFile
    {
        public Guid FileId { get; init; }
        public required string StorageUri { get; init; }
        public required string Checksum { get; init; }
        public required string MediaType { get; init; }
        public long SizeBytes { get; init; }
        public bool IsFrame { get; init; }
    }

    // Caller has already checked the assignment or the reviewer's result scope.
    // AI output has an artifact registration instead of a client upload session.
    private IQueryable<CrewEvidenceFile> CrewEvidenceFiles(Guid project) =>
        from f in db.Files.AsNoTracking()
        let frame = (from artifact in db.Set<AiWorkerArtifact>()
                     join work in db.Set<AiVideoWorkItem>() on artifact.WorkItemId equals work.Id
                     where artifact.FileId == f.Id && artifact.Kind == "FRAME" && artifact.Sha256 == f.Checksum &&
                         artifact.Bytes == f.SizeBytes && work.ProjectId == project && work.CurrentAttemptId == artifact.AttemptId &&
                         work.State == AiVideoWorkState.Ingested
                     select artifact.Id).Any()
        where frame || db.UploadSessions.Any(s => s.FileId == f.Id && s.Status == UploadSessionStatus.Verified &&
            s.SupersededByUploadId == null)
        select new CrewEvidenceFile
        {
            FileId = f.Id,
            StorageUri = f.StorageUri,
            Checksum = f.Checksum,
            MediaType = f.MimeType,
            SizeBytes = f.SizeBytes,
            IsFrame = frame
        };

    private async Task<CrewPreparation> BuildPreparationAsync(CrewTaskRow task, Guid device, Guid registration,
        string version, CrewTaskScope scope, CrewNormalRound? normalRound, CrewTaskEvidence[] roundEvidence,
        CancellationToken ct)
    {
        var ids = scope.Evidence.Concat(roundEvidence).Select(e => e.FileId).Distinct().ToArray();
        CrewEvidenceFile[] files = ids.Length == 0 ? [] : await CrewEvidenceFiles(task.ProjectId)
            .Where(f => ids.Contains(f.FileId)).OrderBy(f => f.FileId).ToArrayAsync(ct);
        if (files.Length != ids.Length) Deny(409, "preparation_incomplete");
        var manifest = Hash(new
        {
            task.Id,
            task.ProjectId,
            task.CrewId,
            task.RevisionId,
            task.EndsAt,
            task.RouteSnapshot,
            task.WorkScope,
            task.PackageId,
            normalRound,
            files
        });
        return new(task.AssignmentId!.Value, device, registration, version, task.Round, manifest);
    }

    private async Task ValidatePreparationAsync(CrewTaskRow task, CrewTaskCommand command, CrewTaskAcceptInput input,
        Guid registration, CancellationToken ct)
    {
        if (command.Preparation is null || input.PreparedFiles is null)
            Deny(409, "preparation_required");
        var scope = Decode<CrewTaskScope>(task.WorkScope);
        var round = await ReadCrewNormalRoundAsync(task, task.Round, ct);
        var extra = round?.Items.Any(item => item.Kind == "VERIFICATION") == true
            ? await ReadCrewNormalSourceEvidenceAsync(task, ct) : [];
        var ids = scope.Evidence.Concat(extra).Select(e => e.FileId).ToHashSet();
        if (input.PreparedFiles.Length != ids.Count || !ids.SetEquals(input.PreparedFiles.Select(f => f.FileId)))
            Deny(409, "preparation_incomplete");
        var policy = await ProjectFastTrackPolicyPins.ReadAsync(db, task.ProjectId, task.Id, ct);
        if (policy is null || policy.RevisionId != task.RevisionId) Deny(409, "policy_mismatch");
        // UpdateCrewOfferAsync has already incremented the in-memory version. The matched
        // If-Match value is the version the device was authorized to prepare.
        var current = await BuildPreparationAsync(task, input.DeviceId, registration, command.ExpectedVersion!,
            scope, round, extra, ct);
        if (current != command.Preparation) Deny(409, "preparation_invalid");
    }
}
