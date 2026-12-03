using System.Text.Json;

namespace RoadGuardSystem.API.Files;

public sealed record VideoPreviewState(string Status, long? SizeBytes = null, long? DurationMs = null,
    string? ChecksumSha256 = null, string? ErrorCode = null);

public sealed class VideoPreviewStore
{
    public const string Profile = "silent-h264-1080-half-v2";
    private readonly string root;

    public VideoPreviewStore(string root)
    {
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("Absolute preview storage path required.");
        this.root = Path.Combine(root, "video-previews", Profile);
    }

    private string DirectoryFor(Guid id, string checksum)
    {
        if (checksum.Length != 64 || !checksum.All(char.IsAsciiHexDigit)) throw new ArgumentException("Invalid source checksum.");
        return Path.Combine(root, id.ToString("N") + "-" + checksum.ToLowerInvariant());
    }

    public string ContentPath(Guid id, string checksum) => Path.Combine(DirectoryFor(id, checksum), "preview.mp4");

    public VideoPreviewState Read(Guid id, string checksum)
    {
        var directory = DirectoryFor(id, checksum);
        var receipt = Path.Combine(directory, "receipt.json");
        if (File.Exists(receipt))
        {
            using var stream = new FileStream(receipt, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var state = JsonSerializer.Deserialize<VideoPreviewState>(stream)!;
            if (state.Status != "READY" || File.Exists(ContentPath(id, checksum))) return state;
        }
        return File.Exists(Path.Combine(directory, "processing")) ? new("PROCESSING") : new("PENDING");
    }

    public Lease? TryStart(Guid id, string checksum)
    {
        if (Read(id, checksum).Status is "READY" or "FAILED") return null;
        var directory = DirectoryFor(id, checksum);
        Directory.CreateDirectory(directory);
        var handle = TryLock(directory);
        if (handle is null) return null;
        try
        {
            if (Read(id, checksum).Status is "READY" or "FAILED") { handle.Dispose(); return null; }
            var lease = new Lease(directory, handle);
            lease.ClearTemporary();
            File.WriteAllText(Path.Combine(directory, "processing"), "");
            return lease;
        }
        catch { handle.Dispose(); throw; }
    }

    public void Retry(Guid id, string checksum)
    {
        var directory = DirectoryFor(id, checksum);
        if (Read(id, checksum).Status != "FAILED") return;
        using var handle = TryLock(directory);
        if (handle is not null && Read(id, checksum).Status == "FAILED") File.Delete(Path.Combine(directory, "receipt.json"));
    }

    public IEnumerable<(Guid Id, string Checksum)> Entries()
    {
        if (!Directory.Exists(root)) yield break;
        foreach (var entry in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(entry);
            if (name.Length == 97 && name[32] == '-' && Guid.TryParseExact(name[..32], "N", out var id)
                && name[33..].All(char.IsAsciiHexDigit)) yield return (id, name[33..]);
        }
    }

    public void RemoveRetired(Guid id, string checksum)
    {
        var directory = DirectoryFor(id, checksum);
        using var handle = TryLock(directory);
        if (handle is null) return;
        foreach (var name in new[] { "source.tmp", "encode.mp4", "receipt.tmp", "processing", "receipt.json", "preview.mp4" })
            File.Delete(Path.Combine(directory, name));
    }

    private static FileStream? TryLock(string directory)
    {
        try { return new FileStream(Path.Combine(directory, "lease"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    public sealed class Lease(string directory, FileStream handle) : IDisposable
    {
        public string Input => Path.Combine(directory, "source.tmp");
        public string Output => Path.Combine(directory, "encode.mp4");

        internal void ClearTemporary()
        {
            File.Delete(Input);
            File.Delete(Output);
            File.Delete(Path.Combine(directory, "receipt.tmp"));
        }

        public void Publish(long durationMs, string checksum)
        {
            var bytes = new FileInfo(Output).Length;
            File.Move(Output, Path.Combine(directory, "preview.mp4"), true);
            Save(new("READY", bytes, durationMs, checksum));
        }

        public void Fail(string code) => Save(new("FAILED", ErrorCode: code));

        private void Save(VideoPreviewState state)
        {
            var temporary = Path.Combine(directory, "receipt.tmp");
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, Path.Combine(directory, "receipt.json"), true);
        }

        public void Dispose()
        {
            try { ClearTemporary(); File.Delete(Path.Combine(directory, "processing")); }
            finally { handle.Dispose(); }
        }
    }
}
