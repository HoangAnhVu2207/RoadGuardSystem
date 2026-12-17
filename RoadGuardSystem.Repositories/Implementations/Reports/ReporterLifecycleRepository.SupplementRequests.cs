using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Reports;

public sealed partial class ReporterLifecycleRepository
{
    public async Task GuardRequestAsync(Guid actorId, Guid caseId, Guid reportId,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken ct)
    {
        if (cases is null) throw new ReporterLifecycleException(503, "dependency_unavailable");
        await cases.GuardAsync(actorId, UserRoleCode.Supervisor, [caseId], null, projectAccess, ct);
        await LockAsync("SELECT CAST(COUNT(*) AS int) AS [Value] FROM [Reports] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={0}", reportId, ct);
        if (!await db.Set<HuyCaseReportLink>().AsNoTracking().AnyAsync(l =>
                l.CaseId == caseId && l.ReportId == reportId && l.EndedAt == null, ct))
            throw new ReporterLifecycleException(404, "not_found");
    }

    public async Task<ReporterSupplementRequestedFact> RequestAsync(Guid actorId, Guid caseId, Guid reportId,
        string expectedVersion, string reasonCode, string message, Guid? correlationId,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("A request requires the receipt transaction.");
        await GuardRequestAsync(actorId, caseId, reportId, projectAccess, ct);
        var incident = await db.IncidentCases.SingleAsync(c => c.Id == caseId, ct);
        if (Convert.ToBase64String(db.Entry(incident).Property<byte[]>("RowVersion").CurrentValue!) != expectedVersion)
            throw new ReporterLifecycleException(412, "concurrency_conflict");
        if (incident.Status != IncidentCaseStatus.Unassigned || incident.ProjectId is not null)
            throw new ReporterLifecycleException(409, "case_already_assigned");
        if (!incident.ActiveReportIds.Contains(reportId)) throw new ReporterLifecycleException(409, "reference_scope_conflict");
        if (!await ReporterSupplementRequest.IsAvailableAsync(db, ct)) throw new ReporterLifecycleException(503, "dependency_unavailable");
        if (await db.Set<ReporterSupplementRequest>().AnyAsync(r => r.ReportId == reportId && r.FulfilledAt == null, ct))
            throw new ReporterLifecycleException(409, "supplement_request_pending");

        var report = await db.Reports.SingleAsync(r => r.Id == reportId, ct);
        var now = DateTimeOffset.UtcNow;
        var requestId = Guid.NewGuid();
        db.Add(new ReporterSupplementRequest
        {
            Id = requestId,
            CaseId = caseId,
            ReportId = reportId,
            ActorId = actorId,
            ReasonCode = reasonCode,
            Message = message,
            RequestedAt = now
        });
        // The Reporter reads the public message through M13. Only the owner receives a notice.
        db.Notifications.Add(Notification.Create(requestId, report.ReporterUserId, nameof(ReporterSupplementRequest),
            requestId, ReporterSupplementRequest.NotificationEvent, "Additional report evidence requested",
            "Open your report to review the request for additional evidence.", now));
        db.OutboxMessages.Add(OutboxMessage.Create(requestId, ReporterSupplementRequest.NotificationEvent, now, correlationId,
            JsonSerializer.Serialize(new { requestId, reportId, recipientUserId = report.ReporterUserId })));
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), actorId, now, "report_supplement_requested", "Report", reportId,
            null, JsonSerializer.Serialize(new { caseId, reportId, requestId }), "Reporter supplement requested",
            "case.supplement.request.v1", correlationId, ["caseId", "reportId", "requestId"]));
        // M14 has no requestId. Rotating the report ETag pins a submission to this request.
        db.Entry(report).Property<long>("Revision").CurrentValue++;
        db.Entry(incident).Property<long>("Revision").CurrentValue++;
        await db.SaveChangesAsync(ct);
        return new(requestId, reportId, "WAITING_REPORTER",
            Convert.ToBase64String(db.Entry(incident).Property<byte[]>("RowVersion").CurrentValue!));
    }

    public Task<OwnReportProgressFact> ProgressAsync(Guid actorId, Guid reportId, CancellationToken ct)
        => InReadTransactionAsync(async () =>
        {
            await GuardAsync(actorId, reportId, [], ct);
            OpenSupplementFact? request = null;
            if (await ReporterSupplementRequest.IsAvailableAsync(db, ct))
                request = await (from pending in db.Set<ReporterSupplementRequest>().AsNoTracking()
                                 join link in db.Set<HuyCaseReportLink>() on pending.CaseId equals link.CaseId
                                 where pending.ReportId == reportId && pending.FulfilledAt == null &&
                                     link.ReportId == reportId && link.EndedAt == null
                                 select new OpenSupplementFact(pending.Id, pending.ReasonCode, pending.Message)).SingleOrDefaultAsync(ct);
            var progress = await PublishedProgressAsync(reportId, request, ct);
            return progress with { ReportCode = await DisplayCodes.GetAsync(db, "REPORT", reportId, ct) };
        }, ct);

    private async Task<OwnReportProgressFact> PublishedProgressAsync(Guid reportId, OpenSupplementFact? request, CancellationToken ct)
    {
        var progress = await ReporterRepairProgress.PublishedAsync(db, reportId, ct);
        var route = await (from link in db.Set<HuyCaseReportLink>()
                           join incident in db.IncidentCases on link.CaseId equals incident.Id
                           where link.ReportId == reportId && link.EndedAt == null
                           select new { link.CaseId, incident.ProjectId }).SingleAsync(ct);
        var status = await ResolvePublicStatusAsync(route.CaseId, route.ProjectId, progress?.Status == "ACCEPTED", ct);
        if (progress is null) return new(reportId, request, 0, 0, [], false, status, []);
        var items = progress.ItemStatuses.Select((state, i) =>
            new PublicRepairItemFact((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), state)).ToArray();
        var completed = items.Count(i => i.Status == "COMPLETED");
        var photos = await ReporterRepairPublication.ReadPhotosAsync(db, reportId, progress, ct);
        return new(reportId, request, completed, items.Length, items, completed > 0 && completed == items.Length,
            status, photos.Select(row => row.Id).ToArray());
    }
}
