using RoadGuardSystem.API.Files;
using Xunit;

namespace RoadGuardSystem.ApiTests.Files;

public sealed class VideoPreviewStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"rg-preview-{Guid.NewGuid():N}");
    private readonly Guid source = Guid.NewGuid();
    private readonly string hash = new('a', 64);

    [Fact]
    public void InterruptedEncodeCanRestartButConcurrentWritersCannotPublish()
    {
        var store = new VideoPreviewStore(root);
        Assert.Equal("PENDING", store.Read(source, hash).Status);
        using (var lease = store.TryStart(source, hash))
        {
            Assert.NotNull(lease);
            Assert.Null(store.TryStart(source, hash));
            Assert.Equal("PROCESSING", store.Read(source, hash).Status);
            File.WriteAllText(lease!.Output, "partial");
        }
        using var recovered = new VideoPreviewStore(root).TryStart(source, hash);
        Assert.NotNull(recovered);
        Assert.False(File.Exists(recovered!.Output));
        File.WriteAllText(recovered.Output, "verified");
        recovered.Publish(2400, new string('b', 64));
        var ready = store.Read(source, hash);
        Assert.Equal("READY", ready.Status);
        Assert.Equal(8L, ready.SizeBytes);
        Assert.Equal(2400L, ready.DurationMs);
        Assert.Null(store.TryStart(source, hash));
        Assert.Equal("PENDING", store.Read(source, new string('c', 64)).Status);
    }

    [Fact]
    public void FailedEncodeRequiresExplicitRetryAndNeverExposesItsOutput()
    {
        var store = new VideoPreviewStore(root);
        using (var lease = store.TryStart(source, hash)!)
        {
            File.WriteAllText(lease.Output, "partial");
            lease.Fail("preview_invalid");
        }
        Assert.Equal("FAILED", store.Read(source, hash).Status);
        Assert.Null(store.TryStart(source, hash));
        Assert.False(File.Exists(store.ContentPath(source, hash)));
        store.Retry(source, hash);
        store.Retry(source, hash);
        Assert.Equal("PENDING", store.Read(source, hash).Status);
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
