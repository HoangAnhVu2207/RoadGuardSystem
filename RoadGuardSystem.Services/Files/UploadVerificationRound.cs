using RoadGuardSystem.Repositories.Files;

namespace RoadGuardSystem.Services.Files;

public sealed class UploadVerificationRound(Guid? signaledId = null)
{
    private IReadOnlyList<UploadVerificationCandidate> _candidates = [];
    private UploadVerificationCandidate? _after;
    private int _next;

    public bool HasMore => _next < _candidates.Count || _after is not null;

    public async Task<UploadPersistenceStatus> ProcessOneAsync(IUploadRepository repository, CancellationToken cancellationToken = default)
    {
        if (signaledId is { } id) return await repository.VerifyAsync(id, cancellationToken);

        if (_next == _candidates.Count)
        {
            // Keyset paging keeps later items reachable when older rows succeed or keep failing.
            var after = _after;
            _after = null;
            _candidates = await repository.GetVerifyingPageAsync(after, cancellationToken);
            _next = 0;
            if (_candidates.Count == 0) return UploadPersistenceStatus.NotFound;
            if (_candidates.Count == UploadVerificationCandidate.PageSize) _after = _candidates[^1];
        }

        // Advance before storage I/O so even an unexpected exception cannot pin this round.
        return await repository.VerifyAsync(_candidates[_next++].Id, cancellationToken);
    }
}
