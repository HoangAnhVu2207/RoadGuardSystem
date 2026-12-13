using RoadGuardSystem.Repositories.Files;

namespace RoadGuardSystem.Services.Files;

public sealed class UploadVerificationRound
{
    private readonly TimeSpan _retryDelay;
    private readonly TimeProvider _clock;
    private readonly Dictionary<Guid, DateTimeOffset> _retryAfter = new();
    private Guid[]? _candidates;
    private int _next;
    public bool AttemptedCandidate { get; private set; }

    public UploadVerificationRound() : this(TimeSpan.Zero, TimeProvider.System) { }

    public UploadVerificationRound(TimeSpan retryDelay, TimeProvider clock)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retryDelay, TimeSpan.Zero);
        _retryDelay = retryDelay;
        _clock = clock;
    }

    public void RefreshCandidates() => _candidates = null;

    public async Task<UploadPersistenceStatus> ProcessOneAsync(IUploadRepository repository, CancellationToken cancellationToken = default)
    {
        AttemptedCandidate = false;
        if (_candidates is null)
        {
            var current = await repository.GetVerifyingIdsAsync(cancellationToken);
            var present = current.ToHashSet();
            foreach (var id in _retryAfter.Keys.Where(id => !present.Contains(id)).ToArray()) _retryAfter.Remove(id);
            var now = _clock.GetUtcNow();
            _candidates = current.Where(id => !_retryAfter.TryGetValue(id, out var due) || due <= now).ToArray();
            _next = 0;
        }

        if (_next == _candidates.Length)
        {
            _candidates = null;
            return UploadPersistenceStatus.NotFound;
        }

        // Advance before awaiting, so an unexpected storage/row exception cannot pin the round.
        var candidate = _candidates[_next++];
        AttemptedCandidate = true;
        if (_next == _candidates.Length) _candidates = null;
        try
        {
            var result = await repository.VerifyAsync(candidate, cancellationToken);
            if (result is UploadPersistenceStatus.StorageUnavailable or UploadPersistenceStatus.Conflict)
                Defer(candidate);
            else _retryAfter.Remove(candidate);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            Defer(candidate);
            throw;
        }
    }

    private void Defer(Guid candidate)
    {
        if (_retryDelay > TimeSpan.Zero) _retryAfter[candidate] = _clock.GetUtcNow() + _retryDelay;
    }
}
