using System.Security.Cryptography;
using System.Text;
using RoadGuardSystem.Services.Processing.Worker;
using Xunit;

namespace RoadGuardSystem.UnitTests.Processing;

public sealed class AiVideoSrtExtractorTests : IDisposable
{
    private const string SourceHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ValidSubtitle = """{"index":2,"codec_type":"subtitle","codec_name":"mov_text"}""";
    private const string Video = """{"index":0,"codec_type":"video","start_time":"5.500000","duration":"2.000000"}""";
    private static readonly byte[] ValidSrt = Encoding.UTF8.GetBytes("1\n00:00:00,500 --> 00:00:03,000\nGPS(106.5, 10.5, 0)\n");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "roadguard-ai-srt-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _fileId = Guid.NewGuid();

    public AiVideoSrtExtractorTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(StagedPath, [1]);
    }

    private string StagedPath => Path.Combine(_root, "staged.tmp");

    [Theory]
    [InlineData(500, 1500, 1500, 2500, null)]
    [InlineData(501, 1500, 1500, 2500, "GPS_COVERAGE_GAP")]
    [InlineData(500, 1500, 1501, 2500, "GPS_COVERAGE_GAP")]
    [InlineData(500, 1500, 1500, 2499, "GPS_COVERAGE_GAP")]
    public async Task ChecksContinuousCoverageOverTheActualVideoStream(
        int start, int firstEnd, int secondStart, int end, string? reason)
    {
        string Timestamp(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds).ToString(@"hh\:mm\:ss\,fff");
        var srt = $"1\n{Timestamp(start)} --> {Timestamp(firstEnd)}\nGPS(106.5, 10.5, 0)\n\n" +
            $"2\n{Timestamp(secondStart)} --> {Timestamp(end)}\nGPS(106.5, 10.5, 0)\n";
        var extractor = Create((tool, _, _, _) => Task.FromResult(tool == "ffprobe"
            ? Probe($",{ValidSubtitle}") : Encoding.UTF8.GetBytes(srt)));

        var result = await extractor.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);

        Assert.Equal("EXTRACTED_VALID", result.Outcome);
        Assert.Equal(500, result.VideoStartMs);
        Assert.Equal(reason, result.CoverageFailure);
    }

    [Fact]
    public async Task RetriesTransientExtractionFailureForTheSameSource()
    {
        var broken = Create((_, _, _, _) => throw new IOException("Media tool unavailable."));
        Assert.Equal("EXTRACTION_FAILED",
            (await broken.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None)).Outcome);

        var recovered = Create((tool, _, _, _) => Task.FromResult(tool == "ffprobe"
            ? Probe($",{ValidSubtitle}") : ValidSrt));
        Assert.Equal("EXTRACTED_VALID",
            (await recovered.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task RestartReusesVerbatimVerifiedSrtAndKeysBySourceIdentityAndHash()
    {
        var extractor = Create((tool, args, _, _) =>
        {
            if (tool == "ffprobe")
            {
                Assert.DoesNotContain("-show_frames", args);
                return Task.FromResult(Probe($",{ValidSubtitle}"));
            }

            Assert.Equal("ffmpeg", tool);
            Assert.Contains("0:2", args);
            Assert.Equal("pipe:1", args[^1]);
            return Task.FromResult(ValidSrt);
        });

        var written = await extractor.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        Assert.Equal("EXTRACTED_VALID", written.Outcome);
        Assert.Equal(2, written.StreamIndex);
        Assert.Equal("be-ffmpeg-dji-v1", written.ExtractorVersion);
        Assert.Equal(2500, written.VideoEndMs);
        Assert.Equal(ValidSrt.LongLength, written.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(ValidSrt)).ToLowerInvariant(), written.Sha256);
        Assert.Equal(ValidSrt, written.Content);

        var restarted = Create((_, _, _, _) => throw new InvalidOperationException("Cache hit must reuse committed output."));
        var read = Assert.IsType<AiVideoSrt>(await restarted.ReadAsync(_fileId, SourceHash, CancellationToken.None));
        Assert.Equal(written.VideoEndMs, read.VideoEndMs);
        Assert.Equal(ValidSrt, read.Content);
        var reused = await restarted.ExtractAsync(_fileId, SourceHash, StagedPath, 2500, CancellationToken.None);
        Assert.Equal(written.Sha256, reused.Sha256);
        Assert.Null(await restarted.ReadAsync(Guid.NewGuid(), SourceHash, CancellationToken.None));
        Assert.Null(await restarted.ReadAsync(_fileId, new string('b', 64), CancellationToken.None));
    }

    [Theory]
    [InlineData("", "NO_SUBTITLE_STREAM")]
    [InlineData(""",{"index":2,"codec_type":"subtitle","codec_name":"dvd_subtitle"}""", "UNSUPPORTED_STREAM")]
    [InlineData(""",{"index":2,"codec_type":"subtitle","codec_name":"mov_text"},{"index":3,"codec_type":"subtitle","codec_name":"subrip"}""", "TELEMETRY_AMBIGUOUS")]
    public async Task RejectsUnusableTrackSetsAndPersistsOutcome(string extraStreams, string expected)
    {
        var extractor = Create((tool, _, _, _) =>
        {
            Assert.Equal("ffprobe", tool);
            return Task.FromResult(Probe(extraStreams));
        });

        var result = await extractor.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        AssertFailure(result, expected, null);
        var restarted = Create((_, _, _, _) => throw new InvalidOperationException("Negative result must survive restart."));
        var retried = await restarted.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        AssertFailure(retried, expected, null);
    }

    [Theory]
    [InlineData("1\n00:00:00,500 --> 00:00:03,000\nGPS(106.5, 91, 0)\n")]
    [InlineData("1\n00:00:00,500 --> 00:00:02,750\nGPS(106.5, 10.5, 0)\n\n2\n00:00:02,750 --> 00:00:03,000\nGPS(106.5, 10.5, 0)\n")]
    [InlineData("1\n00:00:02,600 --> 00:00:03,000\nGPS(106.5, 10.5, 0)\n")]
    public async Task RejectsInvalidGpsAndCuesOutsideOriginalVideoTimeline(string srt)
    {
        var extractor = Create((tool, _, _, _) => Task.FromResult(tool == "ffprobe"
            ? Probe($",{ValidSubtitle}") : Encoding.UTF8.GetBytes(srt)));

        var result = await extractor.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        AssertFailure(result, "INVALID_TELEMETRY", 2);
    }

    [Fact]
    public async Task RejectsNonUtf8Subtitle()
    {
        var extractor = Create((tool, _, _, _) => Task.FromResult(tool == "ffprobe"
            ? Probe($",{ValidSubtitle}") : new byte[] { 0xff, 0xfe }));

        var result = await extractor.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        AssertFailure(result, "INVALID_TELEMETRY", 2);
    }

    [Fact]
    public async Task TimeoutBecomesAStoredFailureWhileCallerCancellationPropagates()
    {
        var extractor = Create(async (_, _, _, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("Only a canceled delay can return.");
        }, TimeSpan.FromMilliseconds(100));

        var timedOut = await extractor.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        AssertFailure(timedOut, "EXTRACTION_FAILED", null);
        AssertFailure(Assert.IsType<AiVideoSrt>(await extractor.ReadAsync(_fileId, SourceHash, CancellationToken.None)),
            "EXTRACTION_FAILED", null);

        using var canceled = new CancellationTokenSource();
        var canceledFile = Guid.NewGuid();
        var running = Create((_, _, _, ct) =>
        {
            canceled.Cancel();
            return Task.FromCanceled<byte[]>(ct);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            running.ExtractAsync(canceledFile, SourceHash, StagedPath, 3000, canceled.Token));
        Assert.Null(await extractor.ReadAsync(canceledFile, SourceHash, CancellationToken.None));
    }

    [Fact]
    public async Task CorruptCachedBytesAreRejectedAndRegenerated()
    {
        var extractor = Create((tool, _, _, _) => Task.FromResult(tool == "ffprobe" ? Probe($",{ValidSubtitle}") : ValidSrt));
        await extractor.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        var cacheFile = Assert.Single(Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories));
        var json = await File.ReadAllTextAsync(cacheFile);
        var payload = Convert.ToBase64String(ValidSrt);
        Assert.Contains(payload, json);
        await File.WriteAllTextAsync(cacheFile, json.Replace(payload, Convert.ToBase64String(new byte[ValidSrt.Length]), StringComparison.Ordinal));

        Assert.Null(await extractor.ReadAsync(_fileId, SourceHash, CancellationToken.None));
        var repaired = await extractor.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        Assert.Equal(ValidSrt, repaired.Content);
        Assert.Equal(ValidSrt, (await extractor.ReadAsync(_fileId, SourceHash, CancellationToken.None))?.Content);
    }

    [Fact]
    public async Task ConcurrentCallersReuseTheSingleCommittedExtraction()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Create(async (tool, _, _, ct) =>
        {
            if (tool != "ffprobe") return ValidSrt;

            entered.SetResult();
            await proceed.Task.WaitAsync(ct);
            return Probe($",{ValidSubtitle}");
        });
        var second = Create((_, _, _, _) => throw new InvalidOperationException("Second caller must reuse first extraction."));

        var a = first.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var b = second.ExtractAsync(_fileId, SourceHash, StagedPath, 3000, CancellationToken.None);
        proceed.SetResult();
        foreach (var result in await Task.WhenAll(a, b))
            Assert.Equal(ValidSrt, result.Content);
        Assert.Single(Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories));
    }

    private AiVideoSrtExtractor Create(Func<string, IReadOnlyList<string>, int, CancellationToken, Task<byte[]>> run,
        TimeSpan? deadline = null) =>
        new(new AiWorkerRuntimeOptions { TempRoot = _root, OperationTimeout = deadline ?? TimeSpan.FromSeconds(10) }, null, run);

    private static byte[] Probe(string extra) => Encoding.UTF8.GetBytes($$$"""{"streams":[{{{Video}}}{{{extra}}}],"format":{"start_time":"5.000000"}}""");

    private static void AssertFailure(AiVideoSrt result, string expected, int? streamIndex)
    {
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(streamIndex, result.StreamIndex);
        Assert.Null(result.Sha256);
        Assert.Null(result.Bytes);
        Assert.Null(result.Content);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
