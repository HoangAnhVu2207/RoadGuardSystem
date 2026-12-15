using System.Diagnostics;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.DTOs.Files;
using Xunit;
using Xunit.Abstractions;

namespace RoadGuardSystem.ApiTests.Files;

public sealed class UploadVerificationTcpTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions TimingJson = new() { WriteIndented = true };
    private sealed class Timing(string workload)
    {
        public string Workload { get; } = workload;
        public Guid UploadId { get; set; }
        public Guid FileId { get; set; }
        public double IntentMs { get; set; }
        public double PartUrlsMs { get; set; }
        public double PutMs { get; set; }
        public double CompleteMs { get; set; }
        public double CompleteToStorageStartMs { get; set; }
        public double CompleteToTerminalMs { get; set; }
        public double StorageStartToObservedTerminalMs { get; set; }
        public string? Terminal { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed record Pending(UploadSessionResponseDto Session, byte[] Bytes, string Checksum,
        string Key, UploadCompleteRequestDto Body, string Version, Timing Timing)
    {
        public long AcknowledgedAt { get; set; }
        public string? Receipt { get; set; }
    }

    [Fact]
    public async Task KestrelSqlMinioMeasuresIdleQueueFailureVideoAndDurableRestart()
    {
        var sql = new AuthenticationSqlServerFixture();
        await sql.InitializeAsync();
        try
        {
            await using var minio = await OwnedWebMinio.StartAsync(createBucket: true);
            var supervisor = await CreateUser(sql, UserRoleCode.Supervisor);
            var pm = await CreateUser(sql, UserRoleCode.ProjectManager);
            await using var host = await UploadVerificationTcpHost.StartAsync(sql, minio, output.WriteLine);
            using var client = host.CreateClient();
            await Login(client, supervisor.Email!);
            var results = new List<Timing>();
            var pdf = Pdf();
            Pending? first = null;
            for (var index = 0; index < 3; index++)
            {
                var idle = await Prepare(client, "idle-pdf-64KiB-" + index, pdf);
                await Complete(client, idle);
                await Terminal(client, host, idle, "VERIFIED");
                results.Add(idle.Timing); first ??= idle;
            }
            using (var create = new HttpRequestMessage(HttpMethod.Post, "/api/v1/projects"))
            {
                create.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
                var verified = await Read(client, first!.Session.Id);
                create.Headers.TryAddWithoutValidation("If-Match", '"' + verified.Version + '"');
                create.Content = JsonContent.Create(new
                {
                    code = "TCP-" + Guid.NewGuid().ToString("N"),
                    name = "Owned TCP verification",
                    primaryPmId = pm.Id,
                    handoverDate = "2026-10-01",
                    warrantyEndDate = "2027-10-01",
                    handoverFileIds = new[] { first.Session.FileId }
                });
                using var created = await client.SendAsync(create);
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            var queued = new List<Pending>();
            for (var index = 0; index < 4; index++) queued.Add(await Prepare(client, "queued-pdf-" + index, pdf));
            foreach (var item in queued) await Complete(client, item);
            foreach (var item in queued) { await Terminal(client, host, item, "VERIFIED"); results.Add(item.Timing); }

            var mismatch = await Prepare(client, "checksum-mismatch", pdf, checksum: new string('a', 64));
            var follower = await Prepare(client, "valid-after-checksum-error", pdf);
            await Complete(client, mismatch); await Complete(client, follower);
            await Terminal(client, host, mismatch, "FAILED");
            await Terminal(client, host, follower, "VERIFIED");
            results.Add(mismatch.Timing); results.Add(follower.Timing);

            var transient = await Prepare(client, "storage-503-then-recovery", pdf);
            var available = await Prepare(client, "valid-after-storage-503", pdf);
            host.UnavailableFile = transient.Session.FileId;
            await Complete(client, transient); await Complete(client, available);
            await Terminal(client, host, available, "VERIFIED");
            Assert.Equal("VERIFYING", (await Read(client, transient.Session.Id)).Status);
            host.UnavailableFile = null;
            await Terminal(client, host, transient, "VERIFIED");
            results.Add(transient.Timing); results.Add(available.Timing);

            var op = await CreateUser(sql, UserRoleCode.DroneOperator);
            Guid projectId, taskId;
            await using (var db = sql.CreateDbContext())
            {
                var project = Project.Create(Guid.NewGuid(), "TCP-V-" + Guid.NewGuid().ToString("N"), "Owned video fixture", null, null, null, null, DateTimeOffset.UtcNow);
                var road = RoadSection.Create(Guid.NewGuid(), project.Id, "TCP");
                var task = SurveyRequest.Create(Guid.NewGuid(), project.Id, road.Id, null, pm.Id, SurveyType.Original,
                    SurveyRequestStatus.Accepted, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
                db.AddRange(project, road, task,
                    new ProjectMember
                    {
                        Id = Guid.NewGuid(),
                        ProjectId = project.Id,
                        UserId = op.Id,
                        RoleCode = UserRoleCode.DroneOperator,
                        ValidFrom = DateOnly.FromDateTime(DateTime.UtcNow),
                        Status = ProjectMemberStatus.Active
                    },
                    SurveyAssignment.Create(Guid.NewGuid(), task.Id, op.Id, pm.Id, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null, null));
                await db.SaveChangesAsync(); projectId = project.Id; taskId = task.Id;
            }
            using var operatorClient = host.CreateClient(); await Login(operatorClient, op.Email!);
            var videoBytes = Video();
            var video = await Prepare(operatorClient, "video-16MiB-controlled-3s-read", videoBytes, projectId: projectId, taskId: taskId);
            host.Gate(video.Session.FileId); await Complete(operatorClient, video);
            await host.GateEntered.WaitAsync(TimeSpan.FromSeconds(45));
            var behindVideo = await Prepare(client, "pdf-arrives-during-video", pdf);
            await Complete(client, behindVideo);
            await Task.Delay(TimeSpan.FromSeconds(3)); host.Release();
            await Terminal(operatorClient, host, video, "VERIFIED");
            await Terminal(client, host, behindVideo, "VERIFIED");
            results.Add(video.Timing); results.Add(behindVideo.Timing);

            var interrupted = await Prepare(client, "cancelled-read-restart-and-complete-replay", pdf);
            host.Gate(interrupted.Session.FileId); await Complete(client, interrupted);
            await host.GateEntered.WaitAsync(TimeSpan.FromSeconds(45));
            using (var premature = new HttpRequestMessage(HttpMethod.Post, "/api/v1/projects"))
            {
                premature.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
                var verifying = await Read(client, interrupted.Session.Id);
                Assert.Equal("VERIFYING", verifying.Status);
                premature.Headers.TryAddWithoutValidation("If-Match", '"' + verifying.Version + '"');
                premature.Content = JsonContent.Create(new
                {
                    code = "TCP-EARLY-" + Guid.NewGuid().ToString("N"),
                    name = "Must reject unverified handover",
                    primaryPmId = pm.Id,
                    handoverDate = "2026-10-01",
                    warrantyEndDate = "2027-10-01",
                    handoverFileIds = new[] { interrupted.Session.FileId }
                });
                using var rejected = await client.SendAsync(premature);
                Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
                Assert.Equal("handover_file_not_ready", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            }
            await host.StopAsync();
            await using (var db = sql.CreateDbContext())
                Assert.Equal(UploadSessionStatus.Verifying, (await db.UploadSessions.AsNoTracking().SingleAsync(x => x.Id == interrupted.Session.Id)).Status);
            host.Release(); await host.RestartAsync();
            using var restarted = host.CreateClient(); await Login(restarted, supervisor.Email!);
            await Terminal(restarted, host, interrupted, "VERIFIED");
            using var replay = await CompleteResponse(restarted, interrupted);
            Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
            Assert.Equal(interrupted.Receipt, await replay.Content.ReadAsStringAsync());
            await using (var db = sql.CreateDbContext())
            {
                Assert.Equal(1, await db.AuditLogs.CountAsync(x => x.EntityId == interrupted.Session.Id && x.EventType == "upload_verification_requested"));
                Assert.Equal(1, await db.IdempotencyRecords.CountAsync(x => x.Operation == "UploadSessionCompleted" && x.IdempotencyKey == interrupted.Key));
                Assert.Equal(1, await db.Files.CountAsync(x => x.Id == interrupted.Session.FileId));
            }
            results.Add(interrupted.Timing);
            var json = JsonSerializer.Serialize(results, TimingJson);
            output.WriteLine(json);
            if (Environment.GetEnvironmentVariable("RG_UPLOAD_TIMING_OUTPUT") is { Length: > 0 } path)
                await File.WriteAllTextAsync(path, json + "\n");
        }
        finally { await sql.DisposeAsync(); }
    }

    private static async Task<ApplicationUser> CreateUser(AuthenticationSqlServerFixture sql, UserRoleCode role)
    {
        var user = await sql.CreateUserAsync("tcp-" + Guid.NewGuid().ToString("N"), "Current1!", role);
        // The generic fixture uses 10k iterations for TestServer. This child uses the real
        // default hasher: provision that format rather than changing production auth options.
        await using var db = sql.CreateDbContext();
        var current = await db.Users.SingleAsync(x => x.Id == user.Id);
        current.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(current, "Current1!");
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task Login(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
    }

    private static async Task<Pending> Prepare(HttpClient client, string label, byte[] bytes, string? checksum = null,
        Guid? projectId = null, Guid? taskId = null)
    {
        checksum ??= Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var timing = new Timing(label); var watch = Stopwatch.StartNew();
        using var intent = new HttpRequestMessage(HttpMethod.Post, projectId.HasValue ? "/api/v1/uploads" : "/api/v1/projects/handover-upload-intents")
        {
            Content = JsonContent.Create(new
            {
                purpose = projectId.HasValue ? "SURVEY_VIDEO" : "DOCUMENT",
                projectId,
                targetId = taskId,
                fileName = projectId.HasValue ? "synthetic.mp4" : "synthetic.pdf",
                mediaType = projectId.HasValue ? "video/mp4" : "application/pdf",
                sizeBytes = bytes.Length,
                checksumSha256 = checksum
            })
        };
        intent.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using var response = await client.SendAsync(intent); Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var session = (await response.Content.ReadFromJsonAsync<UploadSessionResponseDto>())!;
        timing.IntentMs = watch.Elapsed.TotalMilliseconds; timing.UploadId = session.Id; timing.FileId = session.FileId;
        var numbers = Enumerable.Range(1, (bytes.Length - 1) / session.PartSizeBytes + 1).ToArray();
        using var urlsRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/uploads/{session.Id}/part-urls") { Content = JsonContent.Create(new { partNumbers = numbers }) };
        urlsRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N")); watch.Restart();
        using var urls = await client.SendAsync(urlsRequest); Assert.Equal(HttpStatusCode.OK, urls.StatusCode);
        var parts = (await urls.Content.ReadFromJsonAsync<UploadPartUrlsResponseDto>())!.Parts;
        timing.PartUrlsMs = watch.Elapsed.TotalMilliseconds; watch.Restart();
        var completed = new List<CompletedUploadPartDto>();
        using var storage = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        foreach (var part in parts)
        {
            var offset = (part.PartNumber - 1) * session.PartSizeBytes;
            using var payload = new ByteArrayContent(bytes, offset, Math.Min(session.PartSizeBytes, bytes.Length - offset));
            payload.Headers.ContentType = new MediaTypeHeaderValue(projectId.HasValue ? "video/mp4" : "application/pdf");
            using var put = await storage.PutAsync(part.Url, payload);
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            Assert.NotNull(put.Headers.ETag); completed.Add(new(part.PartNumber, put.Headers.ETag.Tag));
        }
        timing.PutMs = watch.Elapsed.TotalMilliseconds;
        var current = await Read(client, session.Id);
        return new(session, bytes, checksum, Guid.NewGuid().ToString("N"), new(completed, checksum), current.Version, timing);
    }

    private static async Task<HttpResponseMessage> CompleteResponse(HttpClient client, Pending pending)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/uploads/{pending.Session.Id}/complete") { Content = JsonContent.Create(pending.Body) };
        request.Headers.Add("Idempotency-Key", pending.Key); request.Headers.TryAddWithoutValidation("If-Match", '"' + pending.Version + '"');
        return await client.SendAsync(request);
    }

    private static async Task Complete(HttpClient client, Pending pending)
    {
        var watch = Stopwatch.StartNew(); using var response = await CompleteResponse(client, pending);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        pending.AcknowledgedAt = Stopwatch.GetTimestamp(); pending.Timing.CompleteMs = watch.Elapsed.TotalMilliseconds;
        pending.Receipt = await response.Content.ReadAsStringAsync();
        using var receipt = JsonDocument.Parse(pending.Receipt);
        Assert.Equal("VERIFYING", receipt.RootElement.GetProperty("status").GetString());
        pending.Timing.CorrelationId = response.Headers.GetValues("X-Correlation-ID").Single();
    }

    private static async Task<UploadSessionResponseDto> Read(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"/api/v1/uploads/{id}"); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<UploadSessionResponseDto>())!;
    }

    private static async Task Terminal(HttpClient client, UploadVerificationTcpHost host, Pending pending, string expected)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(150))
        {
            var state = await Read(client, pending.Session.Id);
            if (state.Status is "VERIFIED" or "FAILED")
            {
                Assert.Equal(expected, state.Status);
                pending.Timing.Terminal = state.Status;
                pending.Timing.CompleteToStorageStartMs = (host.FirstStorageRequest(pending.Session.FileId) - pending.AcknowledgedAt) * 1000.0 / Stopwatch.Frequency;
                pending.Timing.CompleteToTerminalMs = Stopwatch.GetElapsedTime(pending.AcknowledgedAt).TotalMilliseconds;
                pending.Timing.StorageStartToObservedTerminalMs = pending.Timing.CompleteToTerminalMs - pending.Timing.CompleteToStorageStartMs;
                if (Environment.GetEnvironmentVariable("RG_UPLOAD_TIMING_OUTPUT") is { Length: > 0 } path)
                    await File.AppendAllTextAsync(path + ".jsonl", JsonSerializer.Serialize(pending.Timing) + "\n");
                return;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Owned TCP upload did not reach a terminal state.");
    }

    private static byte[] Pdf()
    {
        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var item in new[] { "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 72 72]>>" })
        {
            offsets.Add(text.Length);
            text.Append(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{item}\nendobj\n");
        }
        var xref = "xref\n0 4\n0000000000 65535 f \n" + string.Concat(offsets.Select(x => x.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n"));
        const string trailer = "trailer<</Size 4/Root 1 0 R>>\nstartxref\n";
        const string end = "\n%%EOF\n";
        var padding = 64 * 1024 - text.Length - xref.Length - trailer.Length - 5 - end.Length;
        text.Append('%').Append('x', padding - 2).Append('\n');
        var position = text.Length;
        text.Append(xref).Append(trailer).Append(position.ToString(CultureInfo.InvariantCulture)).Append(end);
        var bytes = Encoding.ASCII.GetBytes(text.ToString());
        Assert.Equal(64 * 1024, bytes.Length);
        return bytes;
    }

    private static byte[] Video()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "RoadGuardSystem.slnx")))
            root = root.Parent ?? throw new InvalidOperationException("Repository root missing.");
        var original = File.ReadAllBytes(Path.Combine(root.FullName, "contracts", "ai", "fixtures", "anh02", "synthetic-road-v1.mp4"));
        var bytes = new byte[16 * 1024 * 1024];
        original.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(original.Length, 4), bytes.Length - original.Length);
        Encoding.ASCII.GetBytes("free").CopyTo(bytes, original.Length + 4);
        RandomNumberGenerator.Fill(bytes.AsSpan(original.Length + 8));
        return bytes;
    }
}
