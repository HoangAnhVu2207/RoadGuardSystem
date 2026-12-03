using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed class RoadCoverageRepository(RoadGuardDbContext db, TimeProvider clock) : IRoadCoverageRepository
{
    private const string Operation = "ld07.road-coverage.confirm.v1";
    private sealed class ReceiptRace : Exception { }
    private sealed class Rejected(int status, string code) : Exception
    { public RoadCoverageResult Result { get; } = new(status, code); }
    private async Task Authority(Guid actor, UserRoleCode role, Guid project, bool write, CancellationToken token)
    {
        await Anh02ReceiptAuthority.LockAsync(db, actor, project, token);
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) || write && role != UserRoleCode.Supervisor ||
            !await new AnhHuyFactsRepository(db).IsCurrentActorAsync(actor, role, token) ||
            (role != UserRoleCode.Supervisor && !await db.ProjectMembers.AsNoTracking().AnyAsync(row => row.ProjectId == project && row.UserId == actor &&
                row.RoleCode == role && row.Status == ProjectMemberStatus.Active && row.ValidFrom <= day &&
                (row.ValidTo == null || row.ValidTo >= day), token))) throw new Rejected(403, "access_forbidden");
        if (!await db.Projects.AsNoTracking().AnyAsync(row => row.Id == project, token))
            throw new Rejected(404, "not_found");
    }
    public async Task<RoadCoverageResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                await Authority(actor, role, project, false, token);
                var view = await ReadCore(project, token);
                var ids = view.History.Select(x => x.ActorId).Distinct().ToArray();
                // History authority has already been checked. Leaving membership does not erase the stored actor.
                var users = await db.Users.AsNoTracking().Where(x => ids.Contains(x.Id) && x.Status == UserStatus.Active)
                    .Select(x => new { x.Id, x.DisplayName }).ToDictionaryAsync(x => x.Id, token);
                var actors = ids.Select(id => users.TryGetValue(id, out var user)
                    ? new RoadCoverageActorFact(id, string.IsNullOrWhiteSpace(user.DisplayName) ? null : user.DisplayName,
                        "CURRENT_ACCOUNT", string.IsNullOrWhiteSpace(user.DisplayName) ? "DISPLAY_NAME_UNAVAILABLE" : null)
                    : new RoadCoverageActorFact(id, null, null, "ACCOUNT_UNAVAILABLE")).ToArray();
                var scopeIds = view.Scopes.Select(row => row.ObligationId).ToArray();
                var scopeDetails = await (from package in db.RepairPackages.AsNoTracking()
                                          where package.ProjectId == project
                                          from obligation in package.Obligations
                                          join defect in db.Defects.AsNoTracking() on obligation.DefectId equals defect.Id
                                          where scopeIds.Contains(obligation.Id) && defect.ProjectId == project
                                          select new RoadCoverageScopeDetails(obligation.Id, package.Id, package.Name, defect.Id,
                                              defect.DefectTypeCode)).ToArrayAsync(token);
                var warrantyIds = view.Sources.Where(row => row.Kind == "WARRANTY").Select(row => row.Id).ToArray();
                var warrantyDetails = await db.Warranties.AsNoTracking().Where(row => row.ProjectId == project && warrantyIds.Contains(row.Id))
                    .Select(row => new RoadCoverageWarrantyDetails(row.Id, row.RoadSectionId, row.HandoverDocumentId,
                        row.HandoverDate, row.Scope, row.Status)).ToArrayAsync(token);
                await tx.CommitAsync(token);
                return new RoadCoverageResult(200, Value: view, Actors: actors, ScopeDetails: scopeDetails, WarrantyDetails: warrantyDetails);
            });
        }
        catch (Rejected rejected) { return rejected.Result; }
    }
    public async Task<HandoverDocumentsResult> ReadHandoverDocumentsAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                // Inventory is for the Supervisor who may attach documents, not a new project-wide file grant.
                await Authority(actor, role, project, true, token);
                var rows = await db.HandoverDocuments.AsNoTracking().Where(row => row.ProjectId == project)
                    .OrderBy(row => row.Id).Select(row => new
                    {
                        row.Id,
                        row.DocumentNo,
                        row.HandoverDate,
                        row.FileId,
                        row.RowVersion,
                        IsMapped = db.Set<RoadCoverageMapping>().Any(mapping => mapping.HandoverDocumentId == row.Id)
                    }).ToArrayAsync(token);
                var items = rows.Select(row => new HandoverDocumentReadFact(row.Id, row.DocumentNo,
                    row.HandoverDate, row.FileId, Convert.ToBase64String(row.RowVersion), row.IsMapped,
                    row.FileId is null && !row.IsMapped)).ToArray();
                await tx.CommitAsync(token);
                return new HandoverDocumentsResult(200, Value: new(project, items));
            });
        }
        catch (Rejected rejected) { return new(rejected.Result.Status, rejected.Result.Code); }
    }
    private async Task<RoadCoverageReadFact> ReadCore(Guid project, CancellationToken token)
    {
        var obligations = await db.RepairObligations.AsNoTracking().Include(row => row.Scope).Where(row =>
            (db.Set<ObligationResponsibility>().Where(owner => owner.ObligationId == row.Id).Select(owner => (Guid?)owner.CurrentProjectId).SingleOrDefault() ?? row.ProjectId) == project)
            .OrderBy(row => row.Id).ToArrayAsync(token);
        var scopes = obligations.Select(row => new RoadCoverageScopeFact(row.Id, row.Scope.PhysicalRoadId, row.Scope.LocationVersion,
            row.Scope.From, row.Scope.To, row.Scope.OffsetFrom, row.Scope.OffsetTo, LD06LifecycleAction.HashScope(row))).ToArray();
        var sources = new List<RoadCoverageSourceFact>();
        var handovers = await db.HandoverDocuments.AsNoTracking().Where(row => row.ProjectId == project).Select(row => row.Id).OrderBy(id => id).ToArrayAsync(token);
        var warranties = await db.Warranties.AsNoTracking().Where(row => row.ProjectId == project).Select(row => row.Id).OrderBy(id => id).ToArrayAsync(token);
        var files = await db.FileScopes.AsNoTracking().Where(row => row.ProjectId == project && row.TargetId == project &&
                (row.Purpose == UploadAdmissionPolicy.MaintenanceBasis || row.Purpose == "TEST_ONLY_COVERAGE"))
            .Select(row => row.FileId).Distinct().OrderBy(id => id).ToArrayAsync(token);
        foreach (var (kind, ids) in new[] { ("HANDOVER", handovers), ("WARRANTY", warranties), ("MAINTENANCE_BASIS", files) })
            foreach (var id in ids)
                if (await RoadCoverageResolver.Source(db, project, kind, id, token, maintenanceOnly: true) is { } source) sources.Add(source.View);
        var history = await db.Set<RoadCoverageMapping>().AsNoTracking().Where(row => row.ProjectId == project).OrderBy(row => row.Id).ToArrayAsync(token);
        var facts = new RoadCoverageReadFact(project, scopes, sources.ToArray(), history, "");
        return facts with { Version = RoadCoverageResolver.Hash(facts) };
    }
    public async Task<RoadCoverageResult> AttachHandoverAsync(HandoverAttachmentCommand command, CancellationToken token)
    {
        const string operation = "project.handover.attach.v1";
        async Task Guard(CancellationToken ct) => await Authority(command.ActorId, command.Role, command.ProjectId, true, ct);
        try
        {
            var result = await new IdempotencyOperationService(db).ExecuteSerializableAsync(command.ActorId, command.ProjectId,
                operation, command.Key, RoadCoverageResolver.Hash(command), async ct =>
                {
                    await Guard(ct);
                    if (await db.IdempotencyRecords.AnyAsync(row => row.ActorUserId == command.ActorId && row.ProjectId == command.ProjectId &&
                        row.Operation == operation && row.IdempotencyKey == command.Key, ct)) throw new ReceiptRace();
                    var before = await ReadCore(command.ProjectId, ct);
                    if (before.Version != command.ExpectedVersion) throw new Rejected(409, "concurrency_conflict");
                    var ready = await (from scope in db.FileScopes.AsNoTracking()
                                       join upload in db.UploadSessions.AsNoTracking() on scope.FileId equals upload.FileId
                                       where scope.FileId == command.FileId && scope.ProjectId == command.ProjectId &&
                                           scope.TargetId == command.ProjectId && scope.Purpose == "DOCUMENT" &&
                                           upload.Purpose == "DOCUMENT" && upload.Status == UploadSessionStatus.Verified
                                       select scope.FileId).AnyAsync(ct);
                    if (!ready) throw new Rejected(409, "handover_file_not_ready");

                    var rows = db.HandoverDocuments.Where(row => row.ProjectId == command.ProjectId);
                    HandoverDocument document;
                    if (command.DocumentNo is { } number && command.HandoverDate is { } date)
                    {
                        if (await rows.AnyAsync(ct)) throw new Rejected(409, "handover_document_exists");
                        document = HandoverDocument.Create(Guid.NewGuid(), command.ProjectId, number, date, command.ActorId, command.FileId, null);
                        db.HandoverDocuments.Add(document);
                    }
                    else
                    {
                        var matches = await rows.Where(row => command.HandoverDocumentId == null || row.Id == command.HandoverDocumentId)
                            .OrderBy(row => row.Id).Take(2).ToArrayAsync(ct);
                        if (matches.Length == 0) throw new Rejected(404, "handover_document_not_found");
                        if (matches.Length > 1) throw new Rejected(409, "handover_document_selection_required");
                        document = matches[0];
                        if (document.FileId is not null || await db.Set<RoadCoverageMapping>().AnyAsync(row => row.HandoverDocumentId == document.Id, ct))
                            throw new Rejected(409, "handover_document_already_linked");
                        document.FileId = command.FileId;
                        document.AcceptedByUserId ??= command.ActorId;
                    }

                    db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, clock.GetUtcNow(),
                        "handover_file_attached", nameof(HandoverDocument), document.Id, null,
                        JsonSerializer.Serialize(new { fileId = command.FileId }, RoadCoverageResolver.Json),
                        "Attach verified project handover document", operation, null, ["fileId"]));
                    await db.SaveChangesAsync(ct);
                    return (document.Id, JsonSerializer.Serialize(await ReadCore(command.ProjectId, ct), RoadCoverageResolver.Json));
                }, token, receiptAccessGuard: Guard);
            if (result.Status == IdempotencyOperationStatus.Conflict) return new(409, "idempotency_key_reused");
            return new(200, Value: JsonSerializer.Deserialize<RoadCoverageReadFact>(result.OutcomeJson, RoadCoverageResolver.Json));
        }
        catch (Rejected rejected) { db.ChangeTracker.Clear(); return rejected.Result; }
        catch (ReceiptRace) { db.ChangeTracker.Clear(); return await AttachHandoverAsync(command, token); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new(409, "concurrency_conflict"); }
    }

    public async Task<RoadCoverageResult> ConfirmAsync(RoadCoverageCommand command, CancellationToken token)
    {
        var input = command.Input;
        if (string.IsNullOrWhiteSpace(command.Key) || command.Key.Length > 150 || command.Key.Any(c => c < 33 || c > 126))
            return new(400, "validation_error");
        if (input is null || command.ActorId == Guid.Empty || command.ProjectId == Guid.Empty || input.ScopeObligationId == Guid.Empty ||
            input.HandoverDocumentId == Guid.Empty || input.SourceId == Guid.Empty || input.SupersedesId == Guid.Empty ||
            input.SourceKind is not ("WARRANTY" or "MAINTENANCE_BASIS") || input.Provenance is not ("REAL_SOURCE" or "TEST_ONLY") ||
            string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000 || input.ApplicableFromUtc == default ||
            input.ApplicableFromUtc >= input.ApplicableToUtc || input.ExpectedScopeHash?.Length != 64 ||
            input.HandoverVersion?.Length != 64 || input.SourceVersion?.Length != 64 || command.ExpectedVersion?.Length != 64)
            return new(400, "validation_error");
        async Task Guard(CancellationToken ct)
        {
            await Authority(command.ActorId, command.Role, command.ProjectId, true, ct);
            var scope = await db.RepairObligations.AsNoTracking().Include(row => row.Scope).SingleOrDefaultAsync(row => row.Id == input.ScopeObligationId, ct);
            if (scope is null || await ObligationResponsibilityScope.ResolveAsync(db, scope.Id, scope.ProjectId, ct) != command.ProjectId)
                throw new Rejected(403, "scope_forbidden");
            if (LD06LifecycleAction.HashScope(scope) != input.ExpectedScopeHash) throw new Rejected(409, "scope_stale");
            var handover = await RoadCoverageResolver.Source(db, command.ProjectId, "HANDOVER", input.HandoverDocumentId, ct);
            var source = await RoadCoverageResolver.Source(db, command.ProjectId, input.SourceKind, input.SourceId, ct);
            if (handover?.View.Version != input.HandoverVersion || source?.View.Version != input.SourceVersion)
                throw new Rejected(409, "coverage_source_stale");
            if (input.Provenance == "REAL_SOURCE" && (handover.Synthetic || source.Synthetic))
                throw new Rejected(409, "synthetic_source_cannot_activate");
        }
        try
        {
            var outcome = await new IdempotencyOperationService(db).ExecuteSerializableAsync(command.ActorId, command.ProjectId,
                Operation, command.Key, RoadCoverageResolver.Hash(command), async ct =>
                {
                    await Guard(ct);
                    if (await db.IdempotencyRecords.AnyAsync(row => row.ActorUserId == command.ActorId && row.ProjectId == command.ProjectId &&
                        row.Operation == Operation && row.IdempotencyKey == command.Key, ct)) throw new ReceiptRace();
                    var view = await ReadCore(command.ProjectId, ct);
                    if (view.Version != command.ExpectedVersion) throw new Rejected(409, "concurrency_conflict");
                    var obligation = await db.RepairObligations.AsNoTracking().Include(row => row.Scope).SingleAsync(row => row.Id == input.ScopeObligationId, ct);
                    var scope = obligation.Scope;
                    var handover = (await RoadCoverageResolver.Source(db, command.ProjectId, "HANDOVER", input.HandoverDocumentId, ct))!;
                    var source = await RoadCoverageResolver.Source(db, command.ProjectId, input.SourceKind, input.SourceId, ct, maintenanceOnly: true)
                        ?? throw new Rejected(409, "coverage_source_stale");
                    var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
                    var from = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(input.ApplicableFromUtc, zone).DateTime);
                    var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(input.ApplicableToUtc.AddTicks(-1), zone).DateTime);
                    if (from < handover.View.From) throw new Rejected(409, "handover_time_mismatch");
                    if (input.SourceKind == "WARRANTY")
                    {
                        var warranty = await db.Warranties.AsNoTracking().SingleAsync(row => row.Id == input.SourceId, ct);
                        if (warranty.RoadSectionId is Guid road && road != scope.PhysicalRoadId ||
                            warranty.HandoverDocumentId is Guid document && document != input.HandoverDocumentId ||
                            from < warranty.WarrantyStartDate || last > warranty.WarrantyEndDate)
                            throw new Rejected(409, "warranty_scope_time_mismatch");
                    }
                    RoadCoverageMapping? previous = null;
                    if (input.SupersedesId is Guid prior)
                    {
                        previous = view.History.SingleOrDefault(row => row.Id == prior);
                        if (previous is null || previous.ScopeObligationId != obligation.Id || previous.Provenance != input.Provenance ||
                            view.History.Any(row => row.SupersedesId == prior)) throw new Rejected(409, "coverage_supersession_conflict");
                    }
                    if (input.Provenance == "REAL_SOURCE" && view.History.Any(row => row.Provenance == "TEST_ONLY" &&
                        (row.SourceKind == input.SourceKind && row.SourceId == input.SourceId || row.HandoverDocumentId == input.HandoverDocumentId)))
                        throw new Rejected(409, "synthetic_source_cannot_activate");
                    var now = clock.GetUtcNow(); var id = Guid.NewGuid();
                    var facts = JsonSerializer.Serialize(new
                    {
                        handover = handover.Facts,
                        coverage = source.Facts,
                        scope = view.Scopes.Single(row => row.ObligationId == obligation.Id),
                        input.Provenance,
                        input.ApplicableFromUtc,
                        input.ApplicableToUtc
                    }, RoadCoverageResolver.Json);
                    var mapping = new RoadCoverageMapping(id, command.ProjectId, obligation.Id, scope.PhysicalRoadId, scope.LocationVersion,
                        scope.From, scope.To, scope.OffsetFrom, scope.OffsetTo, input.ApplicableFromUtc.ToUniversalTime(), input.ApplicableToUtc.ToUniversalTime(),
                        input.HandoverDocumentId, input.HandoverVersion, input.SourceKind, input.SourceId, input.SourceVersion,
                        handover.View.FileId, source.View.FileId, facts, input.Provenance, command.ActorId, now, input.Reason, previous?.Id);
                    db.Add(mapping);
                    db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, now, "road_coverage_confirmed", "RoadCoverageMapping", id, null,
                        JsonSerializer.Serialize(new { mappingId = id, sourceVersion = input.SourceVersion, provenance = input.Provenance }, RoadCoverageResolver.Json),
                        input.Reason, Operation, id, ["mappingId", "sourceVersion", "provenance"]));
                    db.OutboxMessages.Add(OutboxMessage.Create(id, "road.coverage.confirmed.v1", now, id,
                        JsonSerializer.Serialize(new { mappingId = id, projectId = command.ProjectId, sourceVersion = input.SourceVersion }, RoadCoverageResolver.Json)));
                    await db.SaveChangesAsync(ct); await Guard(ct);
                    return (id, JsonSerializer.Serialize(await ReadCore(command.ProjectId, ct), RoadCoverageResolver.Json));
                }, token, receiptAccessGuard: Guard);
            if (outcome.Status == IdempotencyOperationStatus.Conflict) return new(409, "idempotency_key_reused");
            return new(outcome.Status == IdempotencyOperationStatus.Replayed ? 200 : 201, Value:
                JsonSerializer.Deserialize<RoadCoverageReadFact>(outcome.OutcomeJson, RoadCoverageResolver.Json));
        }
        catch (Rejected rejected) { db.ChangeTracker.Clear(); return rejected.Result; }
        catch (ReceiptRace) { db.ChangeTracker.Clear(); return await ConfirmAsync(command, token); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new(409, "concurrency_conflict"); }
    }
}
