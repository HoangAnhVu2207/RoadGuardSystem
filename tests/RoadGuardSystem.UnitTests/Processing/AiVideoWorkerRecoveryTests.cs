using FluentAssertions;
using Microsoft.Extensions.Logging;
using RoadGuardSystem.Repositories.Processing;
using RoadGuardSystem.Services.Processing.Worker;
using Xunit;

namespace RoadGuardSystem.UnitTests.Processing;

public sealed class AiVideoWorkerRecoveryTests
{
    private sealed class CapturedLog : ILogger
    {
        public List<string> Messages { get; } = [];
        public List<Exception?> Exceptions { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            Exceptions.Add(exception);
        }
    }

    [Fact]
    public void DiagnosticFactsNeverExposeExceptionMessagesStacksOrData()
    {
        var logger = new CapturedLog();
        var dataset = Guid.NewGuid();
        var video = Guid.NewGuid();
        var cause = new IOException("sensitive object path and token-value");
        cause.Data["credential"] = "private-value";
        var error = new InvalidOperationException("Released FT95 mapping is not ready.", cause);

        AiVideoWorkerDiagnostics.LogSourceFailure(logger, dataset, video, AiVideoSourceStage.CommitPreparation, error);
        AiVideoWorkerDiagnostics.LogIterationFailure(logger, error);

        logger.Messages.Should().HaveCount(2);
        logger.Messages[0].Should().Contain(dataset.ToString()).And.Contain(video.ToString()).And.Contain("CommitPreparation");
        foreach (var message in logger.Messages)
        {
            message.Should().Contain("AI_MODEL_NOT_READY").And.Contain(typeof(IOException).FullName!);
            message.Should().NotContain(cause.Message).And.NotContain(error.Message).And.NotContain("private-value").And.NotContain("token-value");
        }
        logger.Exceptions.Should().OnlyContain(x => x == null);
    }

    [Fact]
    public void CooldownsAreBoundedAndIsolateConfigurationDatasetAndVideo()
    {
        var schedule = new AiVideoSourceCooldowns();
        var now = DateTimeOffset.UnixEpoch;
        var source = new AiVideoSourceIdentity(Guid.NewGuid(), Guid.NewGuid());
        schedule.Defer("config", source, now, TimeSpan.FromSeconds(30));
        schedule.Deferred("other-config", now).Should().BeEmpty();
        schedule.Deferred("config", now).Should().ContainSingle().Which.Should().Be(source);
        schedule.Deferred("config", now).Should().NotContain(new AiVideoSourceIdentity(Guid.NewGuid(), source.FileId));
        schedule.Deferred("config", now.AddSeconds(30)).Should().BeEmpty();

        for (var i = 0; i < 1050; i++)
            schedule.Defer("config", new(Guid.NewGuid(), Guid.NewGuid()), now, TimeSpan.FromSeconds(30));
        schedule.Deferred("config", now).Should().HaveCount(1024);
        schedule.Deferred("config", now.AddSeconds(30)).Should().BeEmpty();
    }
}
