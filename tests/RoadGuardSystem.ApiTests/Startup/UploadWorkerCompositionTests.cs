using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RoadGuardSystem.API.Workers;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Services.Implementations.Files;
using Xunit;

namespace RoadGuardSystem.ApiTests.Startup;

public sealed class UploadWorkerCompositionTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(10)]
    public async Task WorkerDrainsReadyItemsInFreshScopesWithoutSpinningOnFailures(int count)
    {
        var items = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
        var arrival = Guid.NewGuid();
        var visited = new List<Guid>();
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var awakened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scopes = new HashSet<IUploadRepository>();
        await using var factory = new CustomWebApplicationFactory();
        await using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddScoped<IUploadRepository>(_ =>
            {
                var repo = DispatchProxy.Create<IUploadRepository, QueueProxy>();
                scopes.Add(repo);
                var queue = (QueueProxy)(object)repo;
                queue.Items = items;
                queue.Verify = id =>
                {
                    visited.Add(id);
                    if (visited.Count == items.Length) drained.TrySetResult();
                    if (id == arrival) awakened.TrySetResult();
                    if (id == items[1]) throw new IOException("Temporary read failure");
                    return id == items[0] ? UploadPersistenceStatus.StorageUnavailable : UploadPersistenceStatus.Success;
                };
                return repo;
            });
            services.AddScoped<IUploadService, UploadService>();
        }));
        using var worker = ActivatorUtilities.CreateInstance<UploadVerificationWorker>(app.Services);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await drained.Task.WaitAsync(TimeSpan.FromSeconds(2));
            app.Services.GetRequiredService<UploadVerificationSignal>().Notify(arrival);
            await awakened.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally { await worker.StopAsync(CancellationToken.None); }
        Assert.Equal(items.Append(arrival), visited);
        Assert.Equal(items.Length + 1, scopes.Count);
    }

    public class QueueProxy : DispatchProxy
    {
        public IReadOnlyList<Guid> Items { get; set; } = [];
        public Func<Guid, UploadPersistenceStatus> Verify { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IUploadRepository.GetVerifyingPageAsync) => Task.FromResult<IReadOnlyList<UploadVerificationCandidate>>(
                Items.Select(id => new UploadVerificationCandidate(id, DateTimeOffset.UnixEpoch)).ToArray()),
            nameof(IUploadRepository.VerifyAsync) => Task.FromResult(Verify((Guid)args![0]!)),
            _ => throw new NotSupportedException(targetMethod?.Name)
        };
    }

    [Fact]
    public async Task WorkerWaitsForRecoveryIfTheNextScopeCannotBeCreated()
    {
        var scopes = 0;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var factory = new CustomWebApplicationFactory();
        await using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddScoped<IUploadRepository>(_ =>
            {
                if (++scopes == 2)
                {
                    failed.SetResult();
                    throw new InvalidOperationException("Scope unavailable");
                }
                var repo = DispatchProxy.Create<IUploadRepository, QueueProxy>();
                var queue = (QueueProxy)(object)repo;
                queue.Items = [Guid.NewGuid(), Guid.NewGuid()];
                queue.Verify = _ => UploadPersistenceStatus.Success;
                return repo;
            });
        }));
        using var worker = ActivatorUtilities.CreateInstance<UploadVerificationWorker>(app.Services);
        await worker.StartAsync(CancellationToken.None);
        try { await failed.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
        finally { await worker.StopAsync(CancellationToken.None); }
        Assert.Equal(2, scopes);
    }

    [Theory]
    [InlineData("Production", "127.0.0.1:1", true)]
    [InlineData("Development", "127.0.0.1:1", true)]
    [InlineData("Production", "", false)]
    [InlineData("Testing", "", false)]
    public async Task ConfiguredStorageRegistersVerifierAcrossEnvironments(string environment, string endpoint, bool expected)
    {
        await using var factory = new WorkerCompositionFactory(environment, endpoint);
        using var client = factory.CreateClient();
        Assert.Equal(expected ? 1 : 0, factory.VerifierRegistrations);
    }

    [Fact]
    public void IntegratedModelMatchesSnapshotAndOrdersAdditiveAiMigrationsBeforeHuyTriggers()
    {
        var options = new DbContextOptionsBuilder<RoadGuardDbContext>()
            .UseSqlServer("Server=127.0.0.1,1;Database=DisconnectedModelInspection;Integrated Security=true", sql => sql.UseNetTopologySuite())
            .Options;
        using var db = new RoadGuardDbContext(options);
        Assert.False(db.Database.HasPendingModelChanges());
        var migrations = db.Database.GetMigrations().ToArray();
        var worker = Array.IndexOf(migrations, "20261119161424_AddAiWorkerTransportLedger");
        var telemetry = Array.IndexOf(migrations, "20261119164737_AddAiVideoTelemetryRevisions");
        var outcomes = Array.IndexOf(migrations, "20261119170649_AddAiVideoAttemptOutcomes");
        var field = Array.IndexOf(migrations, "20261123093000_FieldTaskMeasurementDimensions");
        var safety = Array.IndexOf(migrations, "20261123093100_InitialTemporarySafetyResponsibility");
        Assert.True(worker >= 0 && worker < telemetry && telemetry < outcomes && outcomes < field && field < safety);
        var sql = db.GetService<IMigrator>().GenerateScript(migrations[worker - 1], migrations[safety]);
        Assert.Contains("CREATE TABLE [AiVideoWorkItems]", sql);
        Assert.Contains("CREATE TABLE [AiVideoTelemetryRevisions]", sql);
        Assert.Contains("CREATE TABLE [AiVideoAttemptOutcomes]", sql);
        Assert.Contains("CREATE OR ALTER TRIGGER [TR_FieldInspectionTasks_H3Scope]", sql);
        Assert.DoesNotContain("DROP TABLE", sql, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class WorkerCompositionFactory(string environment, string endpoint) : CustomWebApplicationFactory(environment)
    {
        public int VerifierRegistrations { get; private set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Observe the real Program registrations before the platform fixture removes every
            // hosted worker. No worker, SQL connection or storage call runs in this test.
            builder.ConfigureServices((_, services) => VerifierRegistrations = services.Count(x =>
                x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(UploadVerificationWorker)));
            base.ConfigureWebHost(builder);
            builder.UseSetting("MinioStorage:Endpoint", endpoint);
            builder.UseSetting("Anh02:WorkersEnabled", "false");
            builder.UseSetting("AiRealWorker:Enabled", "false");
        }
    }
}
