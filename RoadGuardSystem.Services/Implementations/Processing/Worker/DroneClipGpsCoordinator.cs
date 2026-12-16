using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.Repositories.Implementations.Processing;
using RoadGuardSystem.Repositories.Storage;

namespace RoadGuardSystem.Services.Processing.Worker;

public sealed class DroneClipGpsCoordinator
{
    private static readonly TimeSpan WorkLimit = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan LeaseLimit = TimeSpan.FromMinutes(40);
    private readonly DroneClipSource source;
    private readonly IUploadObjectStorage storage;
    private readonly AiWorkerMediaProbe probe;
    private readonly AiVideoSrtExtractor extractor;
    private readonly TimeProvider clock;
    private readonly string spool;
    private readonly long minimumFreeBytes;

    public DroneClipGpsCoordinator(DroneClipSource source, IUploadObjectStorage storage, DroneClipGpsOptions options, TimeProvider clock)
    {
        this.source = source;
        this.storage = storage;
        this.clock = clock;
        if (!Path.IsPathFullyQualified(options.TempRoot) || string.IsNullOrWhiteSpace(options.FfprobePath) ||
            string.IsNullOrWhiteSpace(options.FfmpegPath) || options.MinimumFreeBytes < 0)
            throw new ArgumentException("Drone GPS worker needs an absolute spool root and media utilities.", nameof(options));

        spool = options.TempRoot;
        minimumFreeBytes = options.MinimumFreeBytes;
        probe = new(options.FfprobePath, restrictToMp4: true);
        extractor = new(new AiWorkerRuntimeOptions
        {
            TempRoot = spool,
            FfprobePath = options.FfprobePath,
            FfmpegPath = options.FfmpegPath,
            OperationTimeout = WorkLimit
        });
    }

    public async Task<bool> TickAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureSpool();
        // Reserve staging capacity before a lease is claimed and charged an attempt.
        await using var slot = TryReserveSpool(Path.Combine(spool, "drone-gps.lock"));
        if (slot is null)
            return false;

        var work = await source.ClaimAsync(clock.GetUtcNow(), LeaseLimit, ct);
        if (work is null)
            return false;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(WorkLimit);
        var token = deadline.Token;
        var input = await source.SourceAsync(work, clock.GetUtcNow(), token);
        if (input is null)
            return false;

        DroneClipGpsResult result;
        try
        {
            result = await ProcessAsync(work, input, token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            result = new("SYSTEM_RETRY", "MEDIA_PROCESSING_TIMEOUT", []);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or FileStorageException)
        {
            result = new("SYSTEM_RETRY", "MEDIA_SOURCE_UNAVAILABLE", []);
        }

        return await source.CompleteAsync(work, result, clock.GetUtcNow(), ct);
    }

    private async Task<DroneClipGpsResult> ProcessAsync(DroneClipWork work, DroneClipInputSource input, CancellationToken ct)
    {
        var drive = new DriveInfo(AiVideoSpoolVolume.ResolvePath(spool, DriveInfo.GetDrives().Select(drive => drive.Name)));
        var freeBytes = drive.AvailableFreeSpace;
        if (input.Video.Bytes > UploadAdmissionPolicy.VideoMaxBytes ||
            freeBytes < minimumFreeBytes || input.Video.Bytes > freeBytes - minimumFreeBytes)
            throw new IOException("Drone GPS media staging capacity is unavailable.");

        var path = Path.Combine(spool, $"drone-{Guid.NewGuid():N}.mp4");
        var staged = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        try
        {
            await using (staged)
                await ReadVerifiedAsync(input.Video, staged, ct);

            AiWorkerVideoMetadata metadata;
            try
            {
                metadata = await probe.ProbeAsync(path, ct);
            }
            catch (InvalidDataException)
            {
                return new("SUPPLEMENT_REQUIRED", "VIDEO_METADATA_INVALID", []);
            }

            DroneClipGpsAssessment gps;
            if (input.Telemetry is { } telemetry)
            {
                using var content = new MemoryStream(checked((int)telemetry.Bytes));
                await ReadVerifiedAsync(telemetry, content, ct);
                gps = DroneClipGps.AssessSidecar(metadata, content.ToArray());
            }
            else
            {
                var extracted = await extractor.ExtractAsync(input.Video.Id, input.Video.Sha256, path, metadata.DurationMs, ct);
                gps = DroneClipGps.AssessEmbedded(metadata, extracted);
            }

            return gps.State == "PASSED"
                ? DroneClipTrack.Project(input.Snapshot, work.LegId, gps.Samples)
                : new(gps.State, gps.Reason, []);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private async Task ReadVerifiedAsync(DroneClipFile file, Stream destination, CancellationToken ct)
    {
        await using var stream = await storage.OpenReadAsync(file.ObjectKey, ct);
        await AiVideoCoordinator.CopySourceAsync(stream, destination, file.Bytes, file.Sha256, ct);
    }

    private static FileStream? TryReserveSpool(string lockPath)
    {
        try
        {
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (File.Exists(lockPath))
        {
            return null;
        }
    }

    private void EnsureSpool()
    {
        for (var directory = new DirectoryInfo(spool); directory is not null; directory = directory.Parent)
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Drone GPS staging requires a regular directory.");
        Directory.CreateDirectory(spool);
    }
}

public sealed class DroneClipGpsOptions
{
    public string TempRoot { get; set; } = string.Empty;
    public string FfprobePath { get; set; } = "ffprobe";
    public string FfmpegPath { get; set; } = "ffmpeg";
    public long MinimumFreeBytes { get; set; } = 1024L * 1024 * 1024;
}
