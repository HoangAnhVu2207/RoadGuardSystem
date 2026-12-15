using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
        using var host = new HostBuilder().Build();
        using var worker = new UploadVerificationWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UploadVerificationWorker>.Instance, new ConfigurationBuilder().Build(), host.Services.GetRequiredService<IHostEnvironment>(), new UploadVerificationSignal());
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
        using var host = new HostBuilder().Build();
        var signal = new UploadVerificationSignal();
        using var worker = new UploadVerificationWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UploadVerificationWorker>.Instance, new ConfigurationBuilder().Build(), host.Services.GetRequiredService<IHostEnvironment>(), signal);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await queue.DiscoveryFailed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            Assert.Equal(1, queue.Discoveries);
            queue.DiscoveryUnavailable = false;
            signal.Notify(queue.HealthyId);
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
        public Guid HealthyId => candidates[^1];
        public int PoisonAttempts => Volatile.Read(ref poisonAttempts);
        public int Discoveries => Volatile.Read(ref discoveries);
        private volatile bool discoveryUnavailable;
        public bool DiscoveryUnavailable { get => discoveryUnavailable; set => discoveryUnavailable = value; }
        public TaskCompletionSource HealthyReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DiscoveryFailed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IUploadRepository.GetVerifyingPageAsync))
            {
                Interlocked.Increment(ref discoveries);
                if (DiscoveryUnavailable) { DiscoveryFailed.TrySetResult(); throw new IOException("Owned SQL outage."); }
                var after = args![0] as UploadVerificationCandidate;
                var start = after is null ? 0 : Array.IndexOf(candidates, after.Id) + 1;
                return Task.FromResult<IReadOnlyList<UploadVerificationCandidate>>(candidates.Skip(start)
                    .Take(UploadVerificationCandidate.PageSize)
                    .Select(id => new UploadVerificationCandidate(id, DateTimeOffset.UnixEpoch)).ToArray());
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
