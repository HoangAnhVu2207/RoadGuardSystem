using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories;

namespace RoadGuardSystem.MobileFixture;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length != 2 || args[0] is not ("prepare" or "smoke" or "status" or "journey" or "route-segment") ||
                !Regex.IsMatch(args[1], "^[a-zA-Z0-9-]{1,60}$", RegexOptions.CultureInvariant))
                throw new FixtureFailure("Use prepare|smoke|status|journey|route-segment and one bounded case-set name.");
            using var locked = new FileStream("/progress/writer.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            await using var fixture = await Fixture.OpenAsync(args[0] == "route-segment" ? args[1] : null);
            await fixture.RunAsync(args[0], args[1]);
            return 0;
        }
        catch (FixtureFailure error) { Console.Error.WriteLine(error.Message); return 1; }
        catch (Exception error)
        {
            // HttpRequestException can contain capabilities; SQL exceptions can contain configuration.
            await File.WriteAllTextAsync("/progress/last-failure.private.txt", error.GetType().FullName + "\n" + error.StackTrace);
            Console.Error.WriteLine($"Fixture stopped: {error.GetType().Name}; no automatic reset or retry mutation. Private values omitted.");
            return 1;
        }
    }
}

internal sealed class FixtureFailure(string message) : Exception(message);
internal sealed record Account(Guid Id, string Key, string Email, int Role, string Password);
internal sealed record Reply(int Status, JsonElement Body, string? ETag);
internal sealed record Step(string Actor, string Path, JsonElement Input, string Key, string? Version, Reply? Reply, string Method = "POST");
internal sealed class Journal
{
    public string Owner { get; set; } = "";
    public Dictionary<string, Step> Steps { get; set; } = [];
    public Dictionary<string, JsonElement> Sets { get; set; } = [];
    public Dictionary<string, JsonElement> Smoke { get; set; } = [];
}

internal sealed partial class Fixture(RoadGuardDbContext db, string owner, Account[] accounts, Journal journal,
    string journalPath = "/progress/journal.private.json") : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly HttpClient api = new() { BaseAddress = new("http://api:8080"), Timeout = TimeSpan.FromSeconds(60) };
    private readonly Dictionary<string, string> tokens = [];
    private readonly List<object> checks = [];
    private string root = "";
    private Guid project;
    private Guid route;
    private Guid set;
    private Guid road;
    private string type = "";
    private bool routeSegmentMode;

    public static async Task<Fixture> OpenAsync(string? routeCase = null)
    {
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync("/handoff/config.json"));
        var value = config.RootElement;
        var owner = Environment.GetEnvironmentVariable("RG_SIGNED_OWNER") ?? "";
        Require(Regex.IsMatch(owner, "^[0-9a-f]{32}$", RegexOptions.CultureInvariant) &&
            value.GetProperty("Handoff").GetProperty("Owner").GetString() == owner &&
            value.GetProperty("Handoff").GetProperty("DataLabel").GetString() == "OWNED_SIGNED_MOBILE_FIXTURE", "Owned fixture configuration required.");
        var connection = new SqlConnectionStringBuilder(value.GetProperty("RoadGuardDatabase").GetProperty("ConnectionString").GetString());
        Require(connection.DataSource == "sql" && connection.InitialCatalog == "RoadGuard_FE_" + owner, "SQL target rejected.");
        var db = new RoadGuardDbContext(new DbContextOptionsBuilder<RoadGuardDbContext>()
            .UseSqlServer(connection.ConnectionString, options => options.UseNetTopologySuite()).Options);
        await db.Database.OpenConnectionAsync();
        using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) + '|' + CONVERT(nvarchar(128),value) FROM sys.extended_properties WHERE name=N'RoadGuardSandboxOwner' AND class=0";
            Require(Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == "roadguard-handoff|" + owner, "Live SQL ownership rejected.");
        }
        Require(!(await db.Database.GetPendingMigrationsAsync()).Any(), "API bootstrap has not applied this fixture's migrations.");
        var accounts = JsonSerializer.Deserialize<Account[]>(await File.ReadAllTextAsync("/handoff/accounts.private.json"), Json)!;
        Require(routeCase is null || Regex.IsMatch(routeCase, "^[a-zA-Z0-9-]{1,60}$", RegexOptions.CultureInvariant), "Invalid route case scope.");
        var journalPath = routeCase is null ? "/progress/journal.private.json" : "/progress/route-" + routeCase + ".private.json";
        var journal = File.Exists(journalPath)
            ? JsonSerializer.Deserialize<Journal>(await File.ReadAllTextAsync(journalPath), Json)!
            : new Journal { Owner = owner };
        Require(journal.Owner == owner, "Journal ownership rejected.");
        return new(db, owner, accounts, journal, journalPath);
    }

    private Account Actor(string key) => accounts.Single(a => a.Key == key);
    private static bool SameJson(JsonElement left, JsonElement right) => System.Text.Json.Nodes.JsonNode.DeepEquals(
        System.Text.Json.Nodes.JsonNode.Parse(left.GetRawText()), System.Text.Json.Nodes.JsonNode.Parse(right.GetRawText()));
    private Guid Id(string name) => new(SHA256.HashData(Encoding.UTF8.GetBytes(owner + ":" + name)).AsSpan(0, 16));
    private async Task SaveAsync()
    {
        await File.WriteAllTextAsync(journalPath + ".tmp", JsonSerializer.Serialize(journal, Json));
        File.Move(journalPath + ".tmp", journalPath, true);
    }

    private async Task LoginAsync(string actor)
    {
        if (!tokens.TryGetValue(actor, out var token))
        {
            var account = Actor(actor);
            using var response = await api.PostAsJsonAsync("/api/v1/auth/android/login", new { email = account.Email, password = account.Password });
            Require((int)response.StatusCode == 200, "Test actor login refused; credential omitted.");
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            token = result.GetProperty("accessToken").GetString()!;
            tokens.Add(actor, token);
        }
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private async Task<Reply> SendAsync(string actor, string path, object? input = null, string? key = null, string? version = null, int expected = 200,
        HttpMethod? method = null)
    {
        await LoginAsync(actor);
        using var request = new HttpRequestMessage(method ?? (input is null ? HttpMethod.Get : HttpMethod.Post), path);
        if (input is not null) request.Content = JsonContent.Create(input, options: Json);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", version);
        using var response = await api.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(string.IsNullOrEmpty(raw) ? "null" : raw);
        var body = document.RootElement.Clone();
        var code = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("code", out var codeValue) ? codeValue.GetString() : null;
        var correlation = response.Headers.TryGetValues("X-Correlation-ID", out var values) ? values.FirstOrDefault() : null;
        checks.Add(new { method = request.Method.Method, path, status = (int)response.StatusCode, code, correlation });
        Require((int)response.StatusCode == expected, $"{request.Method} {path}: HTTP {(int)response.StatusCode}, code={code}, correlation={correlation}; mutation not resent automatically.");
        return new((int)response.StatusCode, body, response.Headers.ETag?.ToString());
    }

    private async Task<Reply> OnceAsync(string actor, string name, string path, object input, string? version = null, int expected = 201,
        HttpMethod? method = null)
    {
        if (!journal.Steps.TryGetValue(name, out var step))
        {
            step = new(actor, path, JsonSerializer.SerializeToElement(input, Json), "signed-fixture-" + Id(name).ToString("N"), version, null,
                method?.Method ?? "POST");
            journal.Steps.Add(name, step);
            await SaveAsync(); // Freeze command/key/body/version before network I/O.
        }
        Require(step.Actor == actor && step.Path == path && step.Method == (method?.Method ?? "POST"), "Existing command lineage differs; refusing adoption.");
        if (step.Reply is not null) return step.Reply;
        var reply = await SendAsync(actor, path, step.Input, step.Key, step.Version, expected, new HttpMethod(step.Method));
        journal.Steps[name] = step with { Reply = reply };
        await SaveAsync();
        return reply;
    }

    private async Task<Guid> UploadAsync(string actor, string name, string purpose, Guid? target,
        byte[]? suppliedBytes = null, string? suppliedMediaType = null, string? suppliedName = null)
    {
        var bytes = suppliedBytes ?? (purpose is "DOCUMENT" or "MAINTENANCE_BASIS" or "HANDOVER_STAGING" ? Pdf() :
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j1ioAAAAASUVORK5CYII="));
        var mime = suppliedMediaType ?? (purpose is "DOCUMENT" or "MAINTENANCE_BASIS" or "HANDOVER_STAGING" ? "application/pdf" : "image/png");
        var checksum = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        object input = purpose == "REPORT_PHOTO" ? new { fileName = "synthetic-local.png", mediaType = mime, sizeBytes = bytes.Length, checksumSha256 = checksum } : new
        {
            purpose = purpose == "HANDOVER_STAGING" ? "DOCUMENT" : purpose,
            projectId = purpose == "HANDOVER_STAGING" ? (Guid?)null : project,
            targetId = target,
            fileName = suppliedName ?? (mime == "application/pdf" ? "SYNTHETIC-LOCAL-NOT-REAL.pdf" : "synthetic-local.png"),
            mediaType = mime,
            sizeBytes = bytes.Length,
            checksumSha256 = checksum
        };
        var uploadRoot = purpose == "REPORT_PHOTO" ? "/api/v1/reporter-evidence/uploads" : "/api/v1/uploads";
        var opened = await OnceAsync(actor, name + ":open", purpose == "HANDOVER_STAGING" ? "/api/v1/projects/handover-upload-intents" : uploadRoot, input);
        var upload = opened.Body.GetProperty("id").GetGuid(); var file = opened.Body.GetProperty("fileId").GetGuid();
        var path = $"{uploadRoot}/{upload}";
        var current = await SendAsync(actor, path);
        if (current.Body.GetProperty("status").GetString() is "UPLOADING" or "PENDING")
        {
            // Capability is used only in memory, never persisted in manifest/journal/logs.
            var parts = await SendAsync(actor, path + "/part-urls", new { partNumbers = new[] { 1 } }, Guid.NewGuid().ToString());
            var signed = new Uri(parts.Body.GetProperty("parts")[0].GetProperty("url").GetString()!);
            Require(signed.Scheme == "http" && signed.Host == "10.0.2.2" && signed.Port == int.Parse(Environment.GetEnvironmentVariable("RG_SIGNED_STORAGE_PORT")!, CultureInfo.InvariantCulture), "Unexpected signed storage authority.");
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectCallback = async (context, cancellation) =>
            {
                Require(context.DnsEndPoint.Host == "10.0.2.2", "Unexpected storage connection.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync("host.docker.internal", context.DnsEndPoint.Port, cancellation); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            }
            };
            using var storage = new HttpClient(handler); using var content = new ByteArrayContent(bytes);
            using var put = await storage.PutAsync(signed, content);
            Require((int)put.StatusCode == 200 && put.Headers.ETag is not null, "Unmodified signed URL PUT/ETag failed; capability omitted.");
            checks.Add(new { method = "PUT", authority = signed.GetLeftPart(UriPartial.Authority), status = 200, etagPresent = true, uriUnmodified = true, emulatorAliasTransport = "host.docker.internal" });
            current = await SendAsync(actor, path);
            await OnceAsync(actor, name + ":complete", path + "/complete", new
            { parts = new[] { new { partNumber = 1, eTag = put.Headers.ETag!.Tag } }, checksumSha256 = checksum }, current.ETag, 202);
        }
        // A bounded read-only verification wait; never mutate UploadSession/StoredFile to fake VERIFIED.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        while (true)
        {
            current = await SendAsync(actor, path);
            var status = current.Body.GetProperty("status").GetString();
            if (status == "VERIFIED") break;
            Require(status is "VERIFYING" or "UPLOADING", "Upload did not verify; prepare a new case if recovery is required.");
            await Task.Delay(500, timeout.Token);
        }
        return file;
    }

    private static byte[] Pdf()
    {
        var text = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int> { 0 };
        string[] objects = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            "<< /Length 99 >>\nstream\nBT /F1 14 Tf 30 700 Td (SYNTHETIC LOCAL FIXTURE - NOT A REAL HANDOVER OR MAINTENANCE RECORD) Tj ET\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"];
        for (var i = 0; i < objects.Length; i++) { offsets.Add(text.Length); text.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var start = text.Length; text.Append(CultureInfo.InvariantCulture, $"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) text.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static void Require(bool condition, string message) { if (!condition) throw new FixtureFailure(message); }
    public async ValueTask DisposeAsync() { api.Dispose(); await db.DisposeAsync(); }
}
