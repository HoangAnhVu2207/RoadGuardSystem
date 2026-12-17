using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private async Task<CrewTaskResponse> ReadCrewProgressAsync(CrewTaskCommand command, CrewTaskRow task, CancellationToken ct)
    {
        await RequireCrewResultSchemaAsync(ct);
        var input = (CrewTaskProgressQuery)command.Input!;
        var round = input.Round ?? task.Round;
        if (round < 1 || round > task.Round || input.BatchId == Guid.Empty) Deny(400, "validation_error");
        if (task.AcceptedAt is null) Deny(409, "assignment_revoked");

        var incidents = await ReadCrewIncidentsAsync(task, round, ct);
        var concluded = task.Kind == "NORMAL" ? [] : incidents.Where(row => row.State == "CONCLUDED").ToArray();
        var normalRound = await ReadCrewNormalRoundAsync(task, round, ct);
        var rows = await CrewResults(task, round).OrderBy(row => row.Id).ToArrayAsync(ct);
        var batches = CrewBatches(task, round);
        if (input.BatchId.HasValue) batches = batches.Where(b => b.BatchId == input.BatchId.Value);
        var batchRows = await batches.OrderBy(b => b.BatchId).ToArrayAsync(ct);
        var scope = Decode<CrewTaskScope>(task.WorkScope);
        var received = normalRound is null ? [] : rows.Where(row =>
            normalRound.Items.Any(item => MatchesCrewNormalReceipt(item, row))).Select(row => row.Id).ToArray();
        var pending = normalRound?.Items.Where(item => !rows.Any(row => MatchesCrewNormalReceipt(item, row))).ToArray();
        var nextRound = normalRound is not null && round < task.Round ? round + 1 : (int?)null;
        return new(200, Value: new
        {
            TaskId = task.Id,
            TaskCode = await DisplayCodes.GetAsync(db, "TASK", task.Id, ct),
            ReceivedIds = rows.Select(row => row.Id).Concat(concluded.Select(row => row.Id)).ToArray(),
            PendingDefectIds = pending is null ? MissingCrewDefects(scope, rows, concluded) :
                pending.Where(item => item.Kind == "NORMAL").Select(item => item.DefectId).ToArray(),
            PendingVerificationTargetIds = task.Kind == "FIELD" ? MissingCrewTargets(scope, rows, concluded) :
                pending?.Where(item => item.Kind == "VERIFICATION").Select(item => item.PointId!.Value).ToArray() ?? [],
            RequiredResultIds = received,
            ReworkDefectIds = normalRound?.Items.Where(item => item.Kind == "NORMAL" && item.PreviousAttemptId.HasValue)
                .Select(item => item.DefectId).ToArray() ?? [],
            Submitted = normalRound is null ? task.Status is CrewTaskState.Completed or CrewTaskState.Submitted :
                normalRound.Row.SubmittedAt.HasValue,
            Version = task.Tag,
            NextRound = nextRound,
            NextEndsAt = nextRound.HasValue ? normalRound!.Row.NextDueAt : null,
            RouteReleased = task.Status == CrewTaskState.Completed,
            RoundDueAt = normalRound?.Row.DueAt ?? task.EndsAt,
            Timing = normalRound?.Row.Timing is { } timing ? Decode<CrewResultTiming>(timing) : null,
            History = rows.Select(row => new { ResultId = row.Id, Timing = ExistingCrewReceipt(row).Timing }),
            Incidents = incidents.Select(row => CrewIncidentView(row, command.Role, task.Status == CrewTaskState.Accepted && round == task.Round)),
            task.AssignmentId,
            Round = round,
            Batches = batchRows.Select(b => new
            {
                b.BatchId,
                Decode<CrewBatchView>(b.Outcome).Receipts
            })
        }, Version: task.Tag);
    }

    private async Task<CrewTaskResponse> FinishCrewTaskAsync(CrewTaskCommand command, CrewTaskRow task, DateTimeOffset now,
        CancellationToken ct)
    {
        await RequireCrewResultSchemaAsync(ct);
        RequireCrewVersion(command, task.Tag);
        var normal = command.Action == CrewTaskAction.SubmitNormal;
        var normalInput = command.Input as CrewTaskSubmitNormalInput;
        var fieldInput = command.Input as CrewTaskCompleteInput;
        var ids = normal ? normalInput!.ResultIds : fieldInput!.ResultIds;
        var finishedAt = normal ? normalInput!.FinishedAt : fieldInput!.FinishedAt;
        var reason = normal ? normalInput!.LateReason : fieldInput!.LateReason;
        var missingCode = normal ? "package_incomplete" : "results_missing";
        if (normal != (task.Kind == "NORMAL") || task.Status != CrewTaskState.Accepted ||
            ids is null || ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length ||
            reason is { Length: > 500 } || finishedAt is null || finishedAt > now || finishedAt < task.AcceptedAt)
            Deny(422, "validation_error");
        if (normal && normalInput!.Round != task.Round) Deny(409, missingCode);

        var incidents = await ReadCrewIncidentsAsync(task, task.Round, ct);
        if (incidents.Any(row => row.Open)) Deny(409, missingCode);
        var concluded = normal ? [] : incidents.Where(row => row.State == "CONCLUDED").ToArray();
        var scope = Decode<CrewTaskScope>(task.WorkScope);
        var normalRound = await ReadCrewNormalRoundAsync(task, task.Round, ct);
        var rows = await CrewResults(task, task.Round).ToArrayAsync(ct);
        if (normalRound is not null)
        {
            rows = rows.Where(row => normalRound.Items.Any(item => MatchesCrewNormalReceipt(item, row))).ToArray();
            if (normalRound.Row.SubmittedAt.HasValue || rows.Length != normalRound.Items.Length)
                Deny(409, missingCode);
        }
        else
        {
            if (normal) rows = rows.Where(row => row.Kind == "NORMAL").ToArray();
            if (MissingCrewDefects(scope, rows, concluded).Length != 0 || MissingCrewTargets(scope, rows, concluded).Length != 0)
                Deny(409, missingCode);
        }
        var expectedIds = rows.Select(row => row.Id).Concat(concluded.Select(row => row.Id)).ToArray();
        if (ids.Length != expectedIds.Length || !ids.ToHashSet().SetEquals(expectedIds))
            Deny(409, missingCode);
        if ((normal || fieldInput?.ZeroFindings != true) && expectedIds.Length == 0 ||
            fieldInput?.ZeroFindings == true && (task.Kind != "SURVEY" || expectedIds.Length != 0))
            Deny(409, missingCode);

        var provenFinishes = rows.Select(row => ExistingCrewReceipt(row).Timing?.FinishedAt).ToArray();
        var provenFinish = concluded.Length == 0 && rows.Length != 0 && provenFinishes.All(value => value.HasValue) &&
            provenFinishes.Max() == finishedAt
            ? finishedAt : null;
        var timing = CrewTiming(normalRound?.Row.DueAt ?? task.EndsAt, provenFinish, now,
            string.IsNullOrWhiteSpace(reason) ? null : reason.Trim());
        task.State = normal ? "SUBMITTED" : "COMPLETED";
        task.Timing = JsonSerializer.Serialize(timing, Json);
        if (normalRound is not null && await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairRounds SET SubmittedAt={now}, Timing={task.Timing}
            WHERE TaskId={task.Id} AND Round={task.Round} AND SubmittedAt IS NULL
            """, ct) != 1)
            Deny(409, missingCode);
        task.Version++;
        await SaveCrewTaskAsync(task, ct);
        await WriteCrewEventAsync(task, command, now, task.Timing, ct);

        if (!normal)
        {
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM dbo.CrewTaskRouteHolds WHERE ProjectId={task.ProjectId} AND RouteId={task.RouteId} AND TaskId={task.Id}
                """, ct) != 1 || !await ProjectFastTrackPolicyPins.ReleaseAsync(db, task.ProjectId, task.Id, now, ct))
                throw new InvalidOperationException("Completing a trip requires the task's current route hold and policy pin.");
        }

        object payload = normal
            ? new { TaskId = task.Id, task.State, NormalReviewReady = true, Version = task.Tag, RouteReleased = false, Timing = timing }
            : new { TaskId = task.Id, task.State, Version = task.Tag, RouteReleased = true, Timing = timing };
        return new(200, Value: payload, Version: task.Tag, ResourceId: task.Id);
    }

    private static Guid[] MissingCrewTargets(CrewTaskScope scope, CrewSyncedRow[] rows, CrewIncidentRow[]? concluded = null) =>
        scope.Targets.Where(target => !rows.Any(row => row.VerificationTargetId == target.PointId) &&
            concluded?.Any(row => row.VerificationTargetId == target.PointId) != true)
            .Select(target => target.PointId).ToArray();

    private static Guid[] MissingCrewDefects(CrewTaskScope scope, CrewSyncedRow[] rows, CrewIncidentRow[]? concluded = null) =>
        scope.Defects.Where(defect => !rows.Any(row => row.DefectId == defect.DefectId &&
            (scope.MeasurementRules is null || row.Kind == "FAST_TRACK" || row.Kind == "OBSERVATION" &&
             (!Decode<JsonElement>(row.ResultJson).TryGetProperty("outcome", out var outcome) || outcome.GetString() != "NO_DEFECT"))) &&
            concluded?.Any(row => row.DefectId == defect.DefectId) != true)
            .Select(defect => defect.DefectId).ToArray();
}
