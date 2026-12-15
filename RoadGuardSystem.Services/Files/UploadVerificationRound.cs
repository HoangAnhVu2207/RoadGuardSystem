using RoadGuardSystem.Repositories.Files;

namespace RoadGuardSystem.Services.Files;

public sealed class UploadVerificationRound(TimeSpan retryDelay, TimeProvider clock)
{
    private readonly Dictionary<Guid, DateTimeOffset> _retryAfter = new();
    private IReadOnlyList<UploadVerificationCandidate> _candidates = [];
    private UploadVerificationCandidate? _after;
    private Guid? _hint;
    private int _next;

    public UploadVerificationRound() : this(TimeSpan.Zero, TimeProvider.System) { }

    public bool AttemptedCandidate { get; private set; }
    public bool HasMore => _next < _candidates.Count || _after is not null;

    public void Prioritize(Guid uploadId) => _hint = uploadId;

    public void RefreshCandidates()
    {
        _candidates = [];
        _next = 0;
        _after = null;

        var now = clock.GetUtcNow();
        foreach (var id in _retryAfter.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToArray())
            _retryAfter.Remove(id);
    }

    public async Task<UploadPersistenceStatus> ProcessOneAsync(IUploadRepository repository, CancellationToken cancellationToken = default)
    {
        AttemptedCandidate = false;
        if (_hint is { } hinted)
        {
            _hint = null;
            return IsCoolingDown(hinted)
                ? UploadPersistenceStatus.NotFound
                : await VerifyAsync(repository, hinted, cancellationToken);
        }

        do
        {
            if (_next == _candidates.Count)
            {
                _candidates = await repository.GetVerifyingPageAsync(_after, cancellationToken);
                _next = 0;
                _after = _candidates.Count == UploadVerificationCandidate.PageSize ? _candidates[^1] : null;
            }

            while (_next < _candidates.Count)
            {
                var candidate = _candidates[_next++].Id;
                if (!IsCoolingDown(candidate))
                    return await VerifyAsync(repository, candidate, cancellationToken);
            }
        }
        while (_after is not null);

        return UploadPersistenceStatus.NotFound;
    }

    private bool IsCoolingDown(Guid uploadId) => _retryAfter.TryGetValue(uploadId, out var due) && due > clock.GetUtcNow();

    private async Task<UploadPersistenceStatus> VerifyAsync(IUploadRepository repository, Guid uploadId, CancellationToken cancellationToken)
    {
        AttemptedCandidate = true;
        try
        {
            var result = await repository.VerifyAsync(uploadId, cancellationToken);
            if (result is UploadPersistenceStatus.StorageUnavailable or UploadPersistenceStatus.Conflict)
                Defer(uploadId);
            else
                _retryAfter.Remove(uploadId);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            Defer(uploadId);
            throw;
        }
    }

    private void Defer(Guid uploadId)
    {
        if (retryDelay > TimeSpan.Zero) _retryAfter[uploadId] = clock.GetUtcNow() + retryDelay;
    }
}
