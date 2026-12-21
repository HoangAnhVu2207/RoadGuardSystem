using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RoadGuardSystem.API.Workers;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Services.Files;
using Xunit;

namespace RoadGuardSystem.ApiTests.Startup;

public sealed class UploadVerificationWorkerTests
{
    [Fact]
    public void HostComposesSignalAndExistingOfflineAdmissionInTheSameRepository()
    {
        using var factory = new CustomWebApplicationFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IUploadRepository>();
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        Assert.NotNull(repository.GetType().GetField("_offlineUploads", fields)!.GetValue(repository));
        Assert.Same(factory.Services.GetRequiredService<IUploadVerificationSignal>(),
            repository.GetType().GetField("_verificationSignal", fields)!.GetValue(repository));
    }

    [Fact]
    public async Task MoreThanOneBatchOfPoisonCandidatesCannotStarveAHealthyFollower()
    {
        var repository = DispatchProxy.Create<IUploadRepository, RepositoryProxy>();
        var queue = (RepositoryProxy)(object)repository;
        var service = DispatchProxy.Create<IUploadService, ServiceProxy>();
        ((ServiceProxy)(object)service).Repository = repository;
        var services = new ServiceCollection(); services.AddScoped(_ => service);
        using var provider = services.BuildServiceProvider();
        using var worker = new UploadVerificationWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UploadVerificationWorker>.Instance, new UploadVerificationSignal());
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await queue.HealthyReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(60, queue.PoisonAttempts);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task FailedDiscoveryBacksOffAndACommittedHintCanWakeIt()
    {
        var repository = DispatchProxy.Create<IUploadRepository, RepositoryProxy>();
        var queue = (RepositoryProxy)(object)repository;
        queue.DiscoveryUnavailable = true;
        var service = DispatchProxy.Create<IUploadService, ServiceProxy>();
        ((ServiceProxy)(object)service).Repository = repository;
        var services = new ServiceCollection(); services.AddScoped(_ => service);
        using var provider = services.BuildServiceProvider();
        var signal = new UploadVerificationSignal();
        using var worker = new UploadVerificationWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UploadVerificationWorker>.Instance, signal);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await queue.DiscoveryFailed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            Assert.Equal(1, queue.Discoveries);
            queue.DiscoveryUnavailable = false;
            signal.Notify();
            await queue.HealthyReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    public class ServiceProxy : DispatchProxy
    {
        public IUploadRepository Repository { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name != nameof(IUploadService.ProcessOneVerificationInRoundAsync)) throw new InvalidOperationException("Unexpected upload call.");
            return ((UploadVerificationRound)args![0]!).ProcessOneAsync(Repository, (CancellationToken)args[1]!);
        }
    }

    public class RepositoryProxy : DispatchProxy
    {
        private readonly Guid[] candidates = Enumerable.Range(0, 61).Select(_ => Guid.NewGuid()).ToArray();
        private int poisonAttempts;
        private int discoveries;
        public int PoisonAttempts => Volatile.Read(ref poisonAttempts);
        public int Discoveries => Volatile.Read(ref discoveries);
        private volatile bool discoveryUnavailable;
        public bool DiscoveryUnavailable { get => discoveryUnavailable; set => discoveryUnavailable = value; }
        public TaskCompletionSource HealthyReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DiscoveryFailed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IUploadRepository.GetVerifyingIdsAsync))
            {
                Interlocked.Increment(ref discoveries);
                if (DiscoveryUnavailable) { DiscoveryFailed.TrySetResult(); throw new IOException("Owned SQL outage."); }
                return Task.FromResult<IReadOnlyList<Guid>>(HealthyReached.Task.IsCompleted ? [] : candidates);
            }
            if (targetMethod.Name != nameof(IUploadRepository.VerifyAsync)) throw new InvalidOperationException("Unexpected repository call.");
            if ((Guid)args![0]! != candidates[^1])
            {
                Interlocked.Increment(ref poisonAttempts);
                throw new IOException("Owned poison candidate.");
            }
            HealthyReached.TrySetResult();
            return Task.FromResult(UploadPersistenceStatus.Success);
        }
    }
}
