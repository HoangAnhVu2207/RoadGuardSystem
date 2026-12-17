using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class NormalExecutionRound
    {
        public int Round { get; set; }
        public DateTimeOffset DueAt { get; set; }
        public DateTimeOffset? NextDueAt { get; set; }
        public DateTimeOffset? SubmittedAt { get; set; }
        public string? Timing { get; set; }
    }

    private sealed class NormalExecutionItem
    {
        public int Round { get; set; }
        public Guid DefectId { get; set; }
        public Guid AttemptId { get; set; }
        public string Kind { get; set; } = "";
        public Guid? PreviousAttemptId { get; set; }
        public Guid? PointId { get; set; }
        public Guid? SourceResultId { get; set; }
        public Guid? ResultId { get; set; }
        public Guid? ResultPointId { get; set; }
        public string? ResultJson { get; set; }
        public string? Decision { get; set; }
        public string? Reason { get; set; }
        public DateTimeOffset? ReviewedAt { get; set; }
        public Guid? ReviewedBy { get; set; }
        public long Version { get; set; }
    }

    private sealed record NormalExecutionEvidence(CrewReviewBeforePhoto[] Before, CrewReviewAfterPhoto[] After,
        CrewTaskEvidence[] EvidenceRefs, CrewResultTiming? Timing, CrewResultPhotoWarning[]? NormalWarnings);

    private async Task<CrewTaskResponse> ReadNormalExecutionAsync(CrewTaskCommand command, CancellationToken ct)
    {
        var package = await LoadNormalPackageAsync(command.ProjectId!.Value, command.TaskId!.Value, ct);
        if (package.FastTrackOnly) return await ReadNormalPlansAsync(command, ct);
        var task = await LoadNormalExecutionTaskAsync(package, ct);
        var rounds = await ReadNormalExecutionRoundsAsync(task, ct);
        var round = RequireNormalExecutionRound(task, rounds);
        var history = await ReadNormalExecutionItemsAsync(package, task, ct);
        var latest = LatestNormalExecutionItems(history);
        var active = latest.Where(item => item.Round == task.Round).ToArray();
        var ready = NormalRoundSubmitted(task, round, active);
        var pm = command.Role == UserRoleCode.ProjectManager;
        var supervisor = command.Role == UserRoleCode.Supervisor;
        var severities = Decode<CrewTaskScope>(task.WorkScope).Defects.ToDictionary(item => item.DefectId, item => item.Severity);
        var defects = await DisplayCodes.MapAsync(db, "DEFECT", history.Select(item => item.DefectId), ct);
        var results = await DisplayCodes.MapAsync(db, "RESULT", history.Select(item => item.ResultId).OfType<Guid>(), ct);
        var rows = latest.Select(View).ToArray();
        return new(200, Value: new
        {
            PackageId = package.Id,
            PackageCode = await DisplayCodes.GetAsync(db, "PACKAGE", package.Id, ct),
            TaskId = task.Id,
            TaskCode = await DisplayCodes.GetAsync(db, "TASK", task.Id, ct),
            PlanRevisionId = package.CurrentRevisionId,
            package.State,
            task.Round,
            Version = package.Tag,
            SubmittedCount = latest.Count(item => item.ResultJson is not null),
            AcceptedCount = latest.Count(NormalLineAccepted),
            Total = latest.Length,
            CurrentRoundRequiredCount = active.Length,
            CurrentRoundReceivedCount = active.Count(item => item.ResultJson is not null),
            NormalReviewReady = ready,
            CanConfirm = supervisor && package.State == "DISPATCHED" && ready && latest.All(NormalLineAccepted),
            Rows = rows,
            History = history.Select(View).ToArray(),
            Rounds = rounds.Select(value => new
            {
                value.Round,
                value.DueAt,
                value.NextDueAt,
                value.SubmittedAt,
                Timing = value.Timing is null ? null : Decode<CrewResultTiming>(value.Timing)
            }).ToArray(),
            EvidenceRefs = rows.SelectMany(row => row.EvidenceRefs).Distinct().ToArray(),
            NextEndsAt = round.NextDueAt ?? (task.Round > 1 && round.SubmittedAt is null ? round.DueAt : null),
            RouteReleased = package.State == "CLOSED",
            round.SubmittedAt,
            round.DueAt,
            Timing = round.Timing is null ? null : Decode<CrewResultTiming>(round.Timing),
            package.ClosedAt,
            package.ClosedBy
        }, Version: package.Tag);

        NormalExecutionView View(NormalExecutionItem item)
        {
            var itemRound = rounds.Single(value => value.Round == item.Round);
            var received = item.ResultJson is not null;
            var evidence = received && itemRound.SubmittedAt.HasValue ? Decode<NormalExecutionEvidence>(item.ResultJson!) : null;
            var state = item.Decision == "ACCEPT" ? "ACCEPTED" : item.Decision ??
                (!received ? "PENDING" : itemRound.SubmittedAt is null ? "RECEIVED" : "SUBMITTED");
            var warnings = evidence?.NormalWarnings ?? [];
            return new(item.DefectId, received ? item.AttemptId : null, item.ResultId,
                item.Round, item.Kind, item.Round != task.Round && item.Decision == "ACCEPT", state,
                received ? CrewVersionTag(item.Version) : null,
                pm && ready && item.Round == task.Round && item.Decision is null && evidence is not null,
                item.SourceResultId, item.PointId ?? item.ResultPointId, item.PreviousAttemptId,
                item.Reason, item.ReviewedAt, item.ReviewedBy,
                evidence?.Before.Select(photo => photo.FileId).ToArray() ?? [],
                evidence?.After.Select(photo => photo.FileId).ToArray() ?? [],
                evidence?.EvidenceRefs ?? [], evidence?.Timing,
                severities.GetValueOrDefault(item.DefectId),
                evidence is null || item.Kind != "NORMAL" ? null : warnings.Length == 0 ? "MATCH" : "WARNING",
                warnings.Length == 0 ? null : warnings.Max(warning => warning.DistanceMeters), warnings,
                defects.GetValueOrDefault(item.DefectId), item.ResultId is Guid id ? results.GetValueOrDefault(id) : null);
        }
    }

    private sealed record NormalExecutionView(Guid DefectId, Guid? AttemptId, Guid? ResultId, int Round, string Kind,
        bool Inherited, string State, string? Version, bool CanReview, Guid? SourceResultId, Guid? PointId,
        Guid? PreviousAttemptId, string? Reason, DateTimeOffset? ReviewedAt, Guid? ReviewedBy,
        Guid[] BeforeFileIds, Guid[] AfterFileIds, CrewTaskEvidence[] EvidenceRefs, CrewResultTiming? Timing, string? Severity,
        string? GpsStatus, double? DistanceM, CrewResultPhotoWarning[] NormalWarnings, string? DefectCode, string? ResultCode);

    private async Task<CrewTaskResponse> WriteNormalExecutionAsync(CrewTaskCommand command, DateTimeOffset now,
        CancellationToken ct)
    {
        var package = await LoadNormalPackageAsync(command.ProjectId!.Value, command.TaskId!.Value, ct);
        if (package.FastTrackOnly)
        {
            if (command.Action != CrewTaskAction.ConfirmNormalPackage) Deny(409, "package_incomplete");
            return await ConfirmFastTrackOnlyPackageAsync(command, package, now, ct);
        }
        var task = await LoadNormalExecutionTaskAsync(package, ct);
        var round = RequireNormalExecutionRound(task, await ReadNormalExecutionRoundsAsync(task, ct));
        var history = await ReadNormalExecutionItemsAsync(package, task, ct);

        return command.Action == CrewTaskAction.ConfirmNormalPackage
            ? await ConfirmNormalPackageAsync(command, package, task, round, history, now, ct)
            : await ReviewNormalAttemptAsync(command, package, task, round, history, now, ct);
    }

    private async Task<CrewTaskResponse> ReviewNormalAttemptAsync(CrewTaskCommand command, NormalPackageRow package,
        CrewTaskRow task, NormalExecutionRound round, NormalExecutionItem[] history, DateTimeOffset now, CancellationToken ct)
    {
        var input = (NormalAttemptReviewInput)command.Input!;
        var item = history.SingleOrDefault(value => value.AttemptId == input.AttemptId);
        if (item is null) Deny(404, "not_found");
        RequireCrewVersion(command, CrewVersionTag(item.Version));
        var active = history.Where(value => value.Round == task.Round).ToArray();
        if (package.State != "DISPATCHED" || item.Round != task.Round || item.Decision is not null ||
            !NormalRoundSubmitted(task, round, active))
            Deny(409, "package_incomplete");

        var reason = input.Reason?.Trim();
        if (input.Decision is not ("ACCEPT" or "REWORK" or "VERIFY_AGAIN") || reason is { Length: > 2000 })
            Deny(422, "validation_error");
        if (input.Decision != "ACCEPT" && string.IsNullOrWhiteSpace(reason)) Deny(422, "reason_required");

        var other = active.Where(value => value.AttemptId != item.AttemptId).ToArray();
        var lastReview = other.All(value => value.Decision is not null);
        var opensRound = lastReview && (input.Decision != "ACCEPT" || other.Any(NeedsAnotherRound));
        if (input.NextEndsAt.HasValue && input.Decision == "ACCEPT" && !opensRound)
            Deny(422, "validation_error");

        var deadline = NormalRepairReviewRules.ResolveDeadline(round.DueAt, round.NextDueAt, input.NextEndsAt, now, opensRound);
        if (deadline.ErrorCode is not null) Deny(409, deadline.ErrorCode);

        var proof = item.Kind == "NORMAL" ? item : history.SingleOrDefault(value => value.ResultId.HasValue &&
            value.ResultId == item.SourceResultId && value.DefectId == item.DefectId && value.Kind == "NORMAL" && value.Round < item.Round);
        if (proof?.ResultJson is null || proof.ResultId is null || proof.ResultPointId is null ||
            (item.Kind == "VERIFICATION" && (item.PointId != proof.ResultPointId || item.ResultPointId != proof.ResultPointId)))
            Deny(409, "package_incomplete");
        var proofResult = proof.ResultId.Value;
        var proofPoint = proof.ResultPointId.Value;

        var version = item.Version + 1;
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairRoundItems
            SET Decision={input.Decision}, Reason={(input.Decision == "ACCEPT" ? null : reason)},
                ReviewedAt={now}, ReviewedBy={command.ActorId}, [Version]={version}
            WHERE TaskId={task.Id} AND [Round]={item.Round} AND DefectId={item.DefectId}
                AND AttemptId={item.AttemptId} AND [Version]={item.Version} AND Decision IS NULL
            """, ct) != 1)
            Deny(412, "concurrency_conflict");
        item.Decision = input.Decision;

        if (deadline.DueAt != round.NextDueAt && (input.NextEndsAt.HasValue || opensRound))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.NormalRepairRounds SET NextDueAt={deadline.DueAt}
                WHERE TaskId={task.Id} AND [Round]={round.Round}
                """, ct);

        if (opensRound)
            await OpenNextNormalRoundAsync(command, task, active.Where(NeedsAnotherRound).ToArray(), deadline.DueAt!.Value, now, ct);

        await IncrementNormalExecutionVersionAsync(package, ct);
        var facts = JsonSerializer.Serialize(new
        {
            packageId = package.Id,
            taskId = task.Id,
            round = item.Round,
            attemptId = item.AttemptId,
            resultId = item.ResultId,
            defectId = item.DefectId,
            input.Decision,
            previousEndsAt = round.NextDueAt,
            nextEndsAt = deadline.DueAt,
            roundOpened = opensRound
        }, Json);
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, now, "normal_attempt_reviewed", "NormalRepairAttempt",
            item.AttemptId, null, facts, reason, "rc4.normal-execution", null,
            ["packageId", "taskId", "round", "attemptId", "resultId", "defectId", "decision", "previousEndsAt", "nextEndsAt", "roundOpened"]));
        await db.SaveChangesAsync(ct);

        var tag = CrewVersionTag(version);
        return new(200, Value: new
        {
            item.AttemptId,
            State = input.Decision == "ACCEPT" ? "ACCEPTED" : input.Decision,
            item.Round,
            Version = tag,
            PackageVersion = package.Tag,
            NextEndsAt = deadline.DueAt,
            NextRound = opensRound ? task.Round : (int?)null,
            RouteReleased = false,
            SourceResultId = input.Decision == "VERIFY_AGAIN" ? (Guid?)proofResult : null,
            PointId = input.Decision == "VERIFY_AGAIN" ? (Guid?)proofPoint : null
        }, Version: tag, ResourceId: item.AttemptId);
    }

    private async Task OpenNextNormalRoundAsync(CrewTaskCommand command, CrewTaskRow task, NormalExecutionItem[] items,
        DateTimeOffset dueAt, DateTimeOffset now, CancellationToken ct)
    {
        task.Round++;
        task.State = "ACCEPTED";
        task.EndsAt = dueAt;
        task.Timing = null;
        task.SnapshotId = Guid.NewGuid();
        task.TimeAnchorId = Guid.NewGuid();
        task.Version++;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairRounds (TaskId,[Round],DueAt) VALUES ({task.Id},{task.Round},{dueAt})
            """, ct);
        foreach (var item in items)
        {
            var verify = item.Decision == "VERIFY_AGAIN";
            var kind = verify ? "VERIFICATION" : "NORMAL";
            var point = verify ? item.PointId ?? item.ResultPointId : null;
            var source = verify ? item.SourceResultId ?? item.ResultId : null;
            if (verify && (point is null || source is null)) Deny(409, "package_incomplete");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.NormalRepairRoundItems (TaskId,[Round],DefectId,AttemptId,Kind,PreviousAttemptId,PointId,SourceResultId)
                VALUES ({task.Id},{task.Round},{item.DefectId},{Guid.NewGuid()},{kind},{item.AttemptId},{point},{source})
                """, ct);
        }

        await SaveCrewTaskAsync(task, ct);
        await WriteCrewEventAsync(task, command, now, JsonSerializer.Serialize(new { task.Round, task.EndsAt }, Json), ct);
    }

    private async Task<CrewTaskRow> LoadNormalExecutionTaskAsync(NormalPackageRow package, CancellationToken ct)
    {
        var id = package.TaskId ?? throw new Denied(409, "package_incomplete");
        var task = await db.Database.SqlQuery<CrewTaskRow>($"""
            SELECT * FROM dbo.CrewTasks
            WHERE ProjectId={package.ProjectId} AND Id={id} AND PackageId={package.Id} AND RouteId={package.RouteId} AND Kind='NORMAL'
            """).SingleOrDefaultAsync(ct);
        if (task is null) Deny(409, "package_incomplete");
        return task;
    }

    private async Task<NormalExecutionRound[]> ReadNormalExecutionRoundsAsync(CrewTaskRow task, CancellationToken ct) =>
        await db.Database.SqlQuery<NormalExecutionRound>($"""
            SELECT [Round],DueAt,NextDueAt,SubmittedAt,Timing FROM dbo.NormalRepairRounds
            WHERE TaskId={task.Id} AND [Round]<={task.Round}
            """).OrderBy(value => value.Round).ToArrayAsync(ct);

    private static NormalExecutionRound RequireNormalExecutionRound(CrewTaskRow task, NormalExecutionRound[] rounds) =>
        rounds.SingleOrDefault(value => value.Round == task.Round) ?? throw new Denied(409, "package_incomplete");

    private async Task<NormalExecutionItem[]> ReadNormalExecutionItemsAsync(NormalPackageRow package, CrewTaskRow task,
        CancellationToken ct) =>
        await db.Database.SqlQuery<NormalExecutionItem>($"""
            SELECT i.[Round],i.DefectId,i.AttemptId,i.Kind,i.PreviousAttemptId,i.PointId,i.SourceResultId,
                r.Id AS ResultId,r.PointId AS ResultPointId,r.ResultJson,i.Decision,i.Reason,i.ReviewedAt,i.ReviewedBy,i.[Version]
            FROM dbo.NormalRepairRoundItems i
            JOIN dbo.NormalRepairPlanItems p ON p.PackageId={package.Id} AND p.RevisionId={package.CurrentRevisionId}
                AND p.DefectId=i.DefectId AND p.Decision='PASS'
            JOIN dbo.NormalRepairRounds roundInfo ON roundInfo.TaskId=i.TaskId AND roundInfo.[Round]=i.[Round]
            LEFT JOIN dbo.CrewTaskResults r ON r.Id=i.ResultId AND r.ProjectId={task.ProjectId} AND r.TaskId=i.TaskId
                AND r.AssignmentId={task.AssignmentId} AND r.[Round]=i.[Round] AND r.DefectId=i.DefectId AND r.Kind=i.Kind
            WHERE i.TaskId={task.Id} AND i.[Round]<={task.Round}
            """).OrderBy(value => value.Round).ThenBy(value => value.DefectId).ToArrayAsync(ct);

    private async Task IncrementNormalExecutionVersionAsync(NormalPackageRow package, CancellationToken ct)
    {
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairPackages SET [Version]=[Version]+1
            WHERE Id={package.Id} AND ProjectId={package.ProjectId} AND [Version]={package.Version} AND State='DISPATCHED'
            """, ct) != 1)
            Deny(412, "concurrency_conflict");
        package.Version++;
    }

    private static NormalExecutionItem[] LatestNormalExecutionItems(NormalExecutionItem[] items) => items
        .GroupBy(value => value.DefectId)
        .Select(group => group.MaxBy(value => value.Round)!)
        .OrderBy(value => value.DefectId).ToArray();

    private static bool NormalRoundSubmitted(CrewTaskRow task, NormalExecutionRound round, NormalExecutionItem[] items) =>
        task.Status == CrewTaskState.Submitted && round.SubmittedAt.HasValue && items.Length > 0 &&
        items.All(item => item.ResultJson is not null);

    private static bool NormalLineAccepted(NormalExecutionItem item) =>
        item.Decision == "ACCEPT" && item.ReviewedBy.HasValue && item.ReviewedAt.HasValue && item.ResultJson is not null;

    private static bool NeedsAnotherRound(NormalExecutionItem item) => item.Decision is "REWORK" or "VERIFY_AGAIN";
}
