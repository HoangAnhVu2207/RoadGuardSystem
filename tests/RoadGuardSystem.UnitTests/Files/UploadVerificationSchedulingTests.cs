using System.Reflection;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Services.Files;
using Xunit;

namespace RoadGuardSystem.UnitTests.Files;

public sealed class UploadVerificationSchedulingTests
{
    [Fact]
    public async Task SignalsCoalesceAndWakeAPendingReader()
    {
        var signal = new UploadVerificationSignal();
        for (var index = 0; index < 1000; index++) signal.Notify();
        await signal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        var waiting = signal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(waiting.IsCompleted);
        signal.Notify();
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task FallbackAndCancellationDoNotLeaveAReaderThatConsumesTheNextSignal()
    {
        var signal = new UploadVerificationSignal();
        await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None);
        using var cancelled = new CancellationTokenSource();
        var waiting = signal.WaitAsync(TimeSpan.FromMinutes(1), cancelled.Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        signal.Notify();
        await signal.WaitAsync(TimeSpan.FromMinutes(1), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task RetryableAndPoisonCandidatesYieldToFollowersAndNewArrivalsUntilCooldownExpires()
    {
        var repository = DispatchProxy.Create<IUploadRepository, QueueProxy>();
        var queue = (QueueProxy)(object)repository;
        var poison = Guid.NewGuid(); var retry = Guid.NewGuid(); var good = Guid.NewGuid(); var arrival = Guid.NewGuid();
        queue.Candidates.AddRange([poison, retry, good]);
        queue.Verify = id => id == poison ? throw new IOException("Owned test poison") :
            Task.FromResult(id == retry ? UploadPersistenceStatus.StorageUnavailable : UploadPersistenceStatus.Success);
        var clock = new Clock();
        var round = new UploadVerificationRound(TimeSpan.FromSeconds(30), clock);
        await Assert.ThrowsAsync<IOException>(() => round.ProcessOneAsync(repository));
        Assert.Equal(UploadPersistenceStatus.StorageUnavailable, await round.ProcessOneAsync(repository));
        Assert.Equal(UploadPersistenceStatus.Success, await round.ProcessOneAsync(repository));
        queue.Candidates.Remove(good); queue.Candidates.Add(arrival);
        round.RefreshCandidates();
        Assert.Equal(UploadPersistenceStatus.Success, await round.ProcessOneAsync(repository));
        Assert.Equal(arrival, queue.Attempts[^1]);
        queue.Candidates.Remove(arrival);
        Assert.Equal(UploadPersistenceStatus.NotFound, await round.ProcessOneAsync(repository));
        clock.Now += TimeSpan.FromSeconds(30);
        queue.Verify = _ => Task.FromResult(UploadPersistenceStatus.Success);
        Assert.Equal(UploadPersistenceStatus.Success, await round.ProcessOneAsync(repository));
        Assert.Equal(poison, queue.Attempts[^1]);
        Assert.Equal(UploadPersistenceStatus.Success, await round.ProcessOneAsync(repository));
        Assert.Equal(retry, queue.Attempts[^1]);
    }

    [Fact]
    public async Task CancellationLeavesDurableCandidateEligibleForANewRound()
    {
        var repository = DispatchProxy.Create<IUploadRepository, QueueProxy>();
        var queue = (QueueProxy)(object)repository;
        queue.Candidates.Add(Guid.NewGuid());
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        queue.Verify = _ => Task.FromCanceled<UploadPersistenceStatus>(cancellation.Token);
        var round = new UploadVerificationRound(TimeSpan.FromSeconds(30), new Clock());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => round.ProcessOneAsync(repository, cancellation.Token));
        queue.Verify = _ => Task.FromResult(UploadPersistenceStatus.Success);
        round.RefreshCandidates();
        Assert.Equal(UploadPersistenceStatus.Success, await round.ProcessOneAsync(repository));
    }

    [Fact]
    public async Task DisappearingCandidateIsDistinguishedFromAnEmptyQueue()
    {
        var repository = DispatchProxy.Create<IUploadRepository, QueueProxy>();
        var queue = (QueueProxy)(object)repository;
        var disappeared = Guid.NewGuid();
        queue.Candidates.AddRange([disappeared, Guid.NewGuid()]);
        queue.Verify = id => Task.FromResult(id == disappeared ? UploadPersistenceStatus.NotFound : UploadPersistenceStatus.Success);
        var round = new UploadVerificationRound();
        Assert.Equal(UploadPersistenceStatus.NotFound, await round.ProcessOneAsync(repository));
        Assert.True(round.AttemptedCandidate);
        Assert.Equal(UploadPersistenceStatus.Success, await round.ProcessOneAsync(repository));
        queue.Candidates.Clear(); round.RefreshCandidates();
        Assert.Equal(UploadPersistenceStatus.NotFound, await round.ProcessOneAsync(repository));
        Assert.False(round.AttemptedCandidate);
    }

    public class QueueProxy : DispatchProxy
    {
        public List<Guid> Candidates { get; } = [];
        public List<Guid> Attempts { get; } = [];
        public Func<Guid, Task<UploadPersistenceStatus>> Verify { get; set; } = _ => Task.FromResult(UploadPersistenceStatus.Success);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IUploadRepository.GetVerifyingIdsAsync))
                return Task.FromResult<IReadOnlyList<Guid>>(Candidates.ToArray());
            if (targetMethod.Name != nameof(IUploadRepository.VerifyAsync)) throw new InvalidOperationException("Unexpected repository operation.");
            var id = (Guid)args![0]!; Attempts.Add(id); return Verify(id);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
