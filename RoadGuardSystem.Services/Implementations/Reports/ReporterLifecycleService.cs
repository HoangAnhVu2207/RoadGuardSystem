using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.DTOs.Reports;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports;
using RoadGuardSystem.Repositories.Implementations.Reports;
using RoadGuardSystem.Repositories.Reports;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Services.Integration;
using RoadGuardSystem.Services.Reports;

namespace RoadGuardSystem.Services.Implementations.Reports;

public sealed class ReporterLifecycleService(IReporterLifecycleRepository repository, IAnhHuyProducerService producer,
    IReporterEvidenceService files, IdempotencyOperationService idempotency, IProjectScopeGuard? scope = null,
    IUploadRepository? uploads = null) : IReporterLifecycleService
{
    public Task<ReporterLifecycleResult> ProgressAsync(Guid actorId, UserRoleCode role, Guid reportId, CancellationToken ct)
        => RunAsync(role, async () => new(200, Progress: await repository.ProgressAsync(actorId, reportId, ct)));

    public async Task<ReporterLifecycleResult> RequestAsync(Guid actorId, UserRoleCode role, Guid caseId, RequestReporterSupplementDto request,
        string key, string expectedVersion, Guid? correlationId, CancellationToken ct)
    {
        if (role != UserRoleCode.Supervisor) return new(403, "access_forbidden");
        if (!Guid.TryParseExact(key, "D", out var commandKey) || commandKey == Guid.Empty) return new(400, "validation_error");
        var reasonCode = request.ReasonCode?.Trim();
        var message = request.Message?.Trim();
        if (string.IsNullOrEmpty(reasonCode)) return new(422, "reason_required");
        if (request.ReportId == Guid.Empty || reasonCode.Length > 100 ||
            string.IsNullOrEmpty(message) || message.Length > 1000) return new(422, "validation_error");
        async Task<bool> Access(Guid project, CancellationToken token)
            => scope is not null && await scope.AuthorizeAsync(actorId, role, project, token) is not null;
        var reportId = request.ReportId;
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { caseId, reportId, expectedVersion, reasonCode, message }))).ToLowerInvariant();
        try
        {
            var result = await Huy01CommandExecution.ExecuteAsync(handler => idempotency.ExecuteAsync(
                actorId, null, $"case.supplement.request.v1.{caseId:N}", commandKey.ToString("D"), fingerprint, handler, ct,
                token => repository.GuardRequestAsync(actorId, caseId, reportId, Access, token)), async token =>
            {
                var issued = await repository.RequestAsync(actorId, caseId, reportId, expectedVersion,
                    reasonCode, message, correlationId, Access, token);
                return (issued.RequestId, JsonSerializer.Serialize(issued));
            }, exception => exception is ReporterLifecycleException { Status: 412 });
            return result.Status == IdempotencyOperationStatus.Conflict ? new(409, "idempotency_conflict")
                : new(201, Requested: JsonSerializer.Deserialize<ReporterSupplementRequestedFact>(result.OutcomeJson));
        }
        catch (CaseWorkflowException e) { return new(e.Status, e.Code); }
        catch (ReporterLifecycleException e) { return new(e.Status, e.Code); }
    }

    public Task<ReporterLifecycleResult> ReadAsync(Guid actorId, UserRoleCode role, Guid reportId, CancellationToken ct)
        => RunAsync(role, async () => new(200, Report: await repository.ReadAsync(actorId, reportId, ct)));

    public Task<ReporterLifecycleResult> ListAsync(Guid actorId, UserRoleCode role, int pageSize, string? cursor, CancellationToken ct, string? search = null)
        => RunAsync(role, async () => pageSize is < 1 or > 100 ? new(400, "validation_error",
            Errors: new Dictionary<string, string[]> { ["pageSize"] = ["pageSize must be 1..100."] })
            : new(200, Page: await repository.ListAsync(actorId, pageSize, cursor, ct, search)));

    public Task<ReporterLifecycleResult> SupplementAsync(Guid actorId, UserRoleCode role, Guid reportId,
        CreateReporterReportRequestDto request, string key, string expectedVersion, Guid? correlationId, CancellationToken ct)
        => RunAsync(role, async () =>
        {
            if (!ReporterIntakeRequestNormalizer.TryNormalize(request, key, out var normalized, out var errors))
                return new(400, "validation_error", Errors: errors);
            await repository.ReadAsync(actorId, reportId, ct);
            var evidence = await ResolveAsync(actorId, normalized!.Evidence, ct);
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { reportId, expectedVersion, normalized.Fingerprint }))).ToLowerInvariant();
            var result = await Huy01CommandExecution.ExecuteAsync(handler => idempotency.ExecuteAsync(actorId, null, "huy01.report.supplement.v1", normalized.IdempotencyKey,
                fingerprint, handler, ct, receiptAccessGuard: token => repository.GuardAsync(actorId, reportId, evidence, token)), async token =>
                {
                    var fresh = await ResolveAsync(actorId, normalized.Evidence, token);
                    var report = await repository.SupplementAsync(actorId, reportId, expectedVersion,
                        normalized.Description, fresh, correlationId, token);
                    return (report.Id, JsonSerializer.Serialize(report with { RepairProgress = null }));
                }, exception => exception is ReporterLifecycleException { Status: 412 });
            return result.Status == IdempotencyOperationStatus.Conflict ? new(409, "idempotency_key_reused")
                : new(200, Report: JsonSerializer.Deserialize<OwnReportDto>(result.OutcomeJson));
        });

    public async Task<UploadServiceResult> DownloadAsync(Guid actorId, UserRoleCode role, Guid reportId, Guid evidenceId, CancellationToken ct)
    {
        if (role != UserRoleCode.Reporter) return new(UploadServiceStatus.Forbidden);
        try
        {
            var reference = await repository.ResolveDownloadAsync(actorId, reportId, evidenceId, ct);
            if (reference.IsRepairPhoto)
                return uploads is null ? new(UploadServiceStatus.StorageUnavailable) :
                    await ReporterRepairImage.ReadAsync(uploads, reference.FileId, evidenceId, ct);
            if (reference.PublicationId is null)
            {
                var resolved = await producer.ResolvePrivateEvidenceAsync(actorId, role, reference.FileId, evidenceId, reference.FileVersion, ct);
                if (resolved.Status != AnhHuyProducerStatus.Ready) return new(resolved.Status switch
                {
                    AnhHuyProducerStatus.Forbidden => UploadServiceStatus.Forbidden,
                    AnhHuyProducerStatus.SourceNotReady => UploadServiceStatus.Conflict,
                    AnhHuyProducerStatus.StaleFile => UploadServiceStatus.PreconditionFailed,
                    _ => UploadServiceStatus.NotFound
                });
            }
            return reference.PublicationId is Guid publication
                ? await files.DownloadPublicationAsync(actorId, role, publication, reportId, evidenceId, ct)
                : await files.DownloadAsync(actorId, role, reference.FileId, cancellationToken: ct);
        }
        catch (ReporterLifecycleException e) { return new(e.Status == 403 ? UploadServiceStatus.Forbidden : UploadServiceStatus.NotFound); }
        catch (ReporterIntakeFactsException) { return new(UploadServiceStatus.Forbidden); }
    }

    private async Task<VerifiedEvidenceReference[]> ResolveAsync(Guid actor, IReadOnlyList<NormalizedReporterEvidence> inputs, CancellationToken ct)
    {
        var evidence = new List<VerifiedEvidenceReference>();
        foreach (var item in inputs)
        {
            var result = await producer.ResolvePrivateEvidenceAsync(actor, UserRoleCode.Reporter, item.FileId, Guid.NewGuid(), item.FileVersion, ct);
            if (result.Status != AnhHuyProducerStatus.Ready) throw new ReporterLifecycleException(
                result.Status == AnhHuyProducerStatus.Forbidden ? 403 : result.Status == AnhHuyProducerStatus.NotFound ? 404 : result.Status == AnhHuyProducerStatus.StaleFile ? 412 : 409,
                result.Status == AnhHuyProducerStatus.Forbidden ? "access_forbidden" : result.Status == AnhHuyProducerStatus.NotFound ? "not_found" : result.Status == AnhHuyProducerStatus.StaleFile ? "concurrency_conflict" : "source_not_ready");
            var facts = result.Facts!.Reference;
            evidence.Add(VerifiedEvidenceReference.Create(facts.EvidenceId, facts.FileId, facts.FileVersion, facts.OwnerUserId, item.CaptureMetadata));
        }
        return evidence.ToArray();
    }

    private static async Task<ReporterLifecycleResult> RunAsync(UserRoleCode role, Func<Task<ReporterLifecycleResult>> action)
    {
        if (role != UserRoleCode.Reporter) return new(403, "access_forbidden");
        try { return await action(); }
        catch (ReporterLifecycleException e) { return new(e.Status, e.Code); }
        catch (ReporterIntakeFactsException e)
        {
            return new(e.Status == ReporterIntakeFactsStatus.StaleFile ? 412 : e.Status == ReporterIntakeFactsStatus.NotFound ? 404 : e.Status == ReporterIntakeFactsStatus.Forbidden ? 403 : 409,
            e.Status == ReporterIntakeFactsStatus.StaleFile ? "concurrency_conflict" : e.Status == ReporterIntakeFactsStatus.NotFound ? "not_found" : e.Status == ReporterIntakeFactsStatus.Forbidden ? "access_forbidden" : "source_not_ready");
        }
    }
}
