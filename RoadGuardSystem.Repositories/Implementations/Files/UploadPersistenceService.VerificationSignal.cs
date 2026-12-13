using Microsoft.Extensions.Options;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Options;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Storage;

namespace RoadGuardSystem.Repositories.Implementations.Files;

public sealed partial class UploadPersistenceService
{
    private readonly IUploadVerificationSignal? _verificationSignal;

    // Keep existing constructors for nonhosted callers. DI selects this full constructor.
    public UploadPersistenceService(RoadGuardDbContext context, IdempotencyOperationService idempotency,
        IUploadObjectStorage storage, IOptions<UploadSessionOptions> options, TimeProvider clock,
        IOfflineUploadAdmissionValidator offline, IUploadVerificationSignal verificationSignal)
        : this(context, idempotency, storage, options, clock, offline)
        => _verificationSignal = verificationSignal;
}
