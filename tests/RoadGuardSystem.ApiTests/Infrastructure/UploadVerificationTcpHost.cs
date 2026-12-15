using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RoadGuardSystem.Repositories.Options;

[assembly: HostingStartup(typeof(RoadGuardSystem.ApiTests.Infrastructure.UploadTimingHostingStartup))]

namespace RoadGuardSystem.ApiTests.Infrastructure;

// Loaded only by the owned child process, through its test assembly deps file.
public sealed class UploadTimingHostingStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder) => builder.ConfigureServices(services =>
    {
        var root = Environment.GetEnvironmentVariable("RG_UPLOAD_TIMING_ROOT")
            ?? throw new InvalidOperationException("Owned timing root is required.");
        services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "keys")));
    });
}

// The API is a real child Kestrel process. Only the owned storage dependency is
// fault-injected; successful checks always assemble/read/hash the real MinIO object.
internal sealed class UploadVerificationTcpHost : IAsyncDisposable
{
    private readonly AuthenticationSqlServerFixture sql;
    private readonly MinioStorageOptions storage;
    private readonly WebApplication gateway;
    private readonly HttpClient forward = new(new SocketsHttpHandler { UseProxy = false });
    private readonly ConcurrentDictionary<Guid, long> started = new();
    private readonly string ownedRoot = Path.Combine(Path.GetTempPath(), "rg-upload-timing-" + Guid.NewGuid().ToString("N"));
    private Process? process;
    private Task<string>? stdout;
    private Task<string>? stderr;
    private Action<string>? diagnostics;
    private string[] secrets = [];
    private readonly object faultLock = new();
    private Guid? unavailableFile;
    private Guid? gated;
    private TaskCompletionSource entered = NewCompletion();
    private TaskCompletionSource released = NewCompletion();
    public Guid? UnavailableFile
    {
        get { lock (faultLock) return unavailableFile; }
        set { lock (faultLock) unavailableFile = value; }
    }
    public Uri Address { get; }
    public string GatewayAddress { get; }
    public Task GateEntered { get { lock (faultLock) return entered.Task; } }

    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private UploadVerificationTcpHost(AuthenticationSqlServerFixture sql, MinioStorageOptions storage,
        WebApplication gateway, string gatewayAddress, Uri address)
    {
        this.sql = sql; this.storage = storage; this.gateway = gateway;
        GatewayAddress = gatewayAddress; Address = address;
    }

    public static async Task<UploadVerificationTcpHost> StartAsync(AuthenticationSqlServerFixture sql, OwnedWebMinio minio,
        Action<string> diagnostics)
    {
        if (!AuthenticationSqlServerFixture.IsOwnedConnectionString(sql.ConnectionString))
            throw new InvalidOperationException("TCP host requires a fixture-owned database.");
        var services = new ServiceCollection(); services.AddOptions(); minio.Configure(services);
        using var provider = services.BuildServiceProvider();
        var storage = provider.GetRequiredService<IOptions<MinioStorageOptions>>().Value;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        UploadVerificationTcpHost? host = null;
        app.Run(context => host!.ForwardAsync(context));
        await app.StartAsync();
        var gatewayAddress = app.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single();
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        host = new(sql, storage, app, gatewayAddress, new Uri($"http://127.0.0.1:{port}"));
        host.diagnostics = diagnostics;
        try { await host.RestartAsync(); return host; }
        catch { await host.DisposeAsync(); throw; }
    }

    public void Gate(Guid fileId)
    {
        lock (faultLock) { gated = fileId; entered = NewCompletion(); released = NewCompletion(); }
    }

    public void Release() { lock (faultLock) { gated = null; released.TrySetResult(); } }
    public long FirstStorageRequest(Guid fileId) => started[fileId];

    private async Task ForwardAsync(HttpContext context)
    {
        var leaf = context.Request.Path.Value?.Split('/')[^1];
        var verificationRequest = context.Request.Method == "POST" && context.Request.Query.ContainsKey("uploadId") ||
            context.Request.Method == "GET" && !context.Request.QueryString.HasValue;
        if (Guid.TryParseExact(leaf, "N", out var fileId) && verificationRequest)
        {
            started.TryAdd(fileId, Stopwatch.GetTimestamp());
            if (UnavailableFile == fileId)
            {
                context.Response.StatusCode = 503;
                context.Response.ContentType = "application/xml";
                await context.Response.WriteAsync("<Error><Code>ServiceUnavailable</Code><Message>Owned test fault</Message></Error>");
                return;
            }
            Task? wait = null;
            lock (faultLock)
            {
                if (gated == fileId && context.Request.Method == "GET")
                {
                    entered.TrySetResult();
                    wait = released.Task;
                }
            }
            if (wait is not null) await wait.WaitAsync(context.RequestAborted);
        }
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method),
            storage.Endpoint.TrimEnd('/') + context.Request.Path + context.Request.QueryString);
        // S3 signs content headers even on an empty initiation request.
        request.Content = new StreamContent(context.Request.Body);
        request.Content.Headers.ContentLength = context.Request.ContentLength ??
            (context.Request.Headers.ContainsKey("Transfer-Encoding") ? null : 0);
        foreach (var header in context.Request.Headers)
        {
            if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
            if (header.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()) && request.Content is not null)
                request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
        }
        // Preserve the signed Host/path/query; only the socket destination changes.
        request.Headers.Host = context.Request.Host.Value;
        using var response = await forward.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
            diagnostics?.Invoke($"Owned storage gateway status {(int)response.StatusCode} ({context.Request.Method}); no signed URI logged.");
        context.Response.StatusCode = (int)response.StatusCode;
        foreach (var header in response.Headers.Concat(response.Content.Headers))
            if (!header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
                !header.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase))
                context.Response.Headers[header.Key] = header.Value.ToArray();
        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    public HttpClient CreateClient() => new(new SocketsHttpHandler { UseProxy = false })
    { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(20) };

    public async Task RestartAsync()
    {
        await StopAsync();
        var assembly = typeof(Program).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(assembly)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        Directory.CreateDirectory(ownedRoot);
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--depsfile");
        start.ArgumentList.Add(Path.ChangeExtension(typeof(UploadVerificationTcpHost).Assembly.Location, ".deps.json"));
        start.ArgumentList.Add(assembly);
        var environment = new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Testing",
            ["DOTNET_ENVIRONMENT"] = "Testing",
            ["ASPNETCORE_URLS"] = Address.ToString(),
            ["ROADGUARD_HANDOFF"] = "0",
            ["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = typeof(UploadVerificationTcpHost).Assembly.GetName().Name!,
            ["RG_UPLOAD_TIMING_ROOT"] = ownedRoot,
            ["FileStorage__RootPath"] = Path.Combine(ownedRoot, "files"),
            ["RoadGuardDatabase__ConnectionString"] = sql.ConnectionString,
            ["RoadGuardDatabase__InitializeOnStartup"] = "false",
            ["RoadGuardDatabase__SeedDevelopmentUsers"] = "false",
            ["RoadGuardDatabase__EnableSensitiveDataLogging"] = "false",
            ["ServerDeployment__Enabled"] = "false",
            ["Sandbox__Enabled"] = "false",
            ["AiRealWorker__Enabled"] = "false",
            ["AiServiceJwt__Enabled"] = "false",
            ["Anh02__WorkersEnabled"] = "false",
            ["Anh02__MockEnabled"] = "false",
            ["Jwt__Issuer"] = AuthenticationWebApplicationFactory.TestIssuer,
            ["Jwt__Audience"] = AuthenticationWebApplicationFactory.TestAudience,
            ["Jwt__ActiveKeyId"] = AuthenticationWebApplicationFactory.CurrentKeyId,
            ["Jwt__AccessTokenLifetimeMinutes"] = "60",
            ["Jwt__SessionLifetimeHours"] = "24",
            ["Jwt__RefreshTokenLifetimeDays"] = "7",
            ["Jwt__SigningKeys__test-current"] = Convert.ToBase64String(AuthenticationWebApplicationFactory.CurrentSigningKey),
            ["PasswordChangeFingerprint__Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
            ["IdentityOnboarding__Secret"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
            ["MinioStorage__Endpoint"] = GatewayAddress,
            ["MinioStorage__PublicEndpoint"] = storage.PublicEndpoint,
            ["MinioStorage__BucketName"] = storage.BucketName,
            ["MinioStorage__AccessKey"] = storage.AccessKey,
            ["MinioStorage__SecretKey"] = storage.SecretKey,
            ["MinioStorage__UseSsl"] = "false",
            ["Logging__LogLevel__Default"] = "Warning",
            ["Logging__LogLevel__Microsoft"] = "Warning"
        };
        foreach (var pair in environment) start.Environment[pair.Key] = pair.Value;
        secrets = environment.Where(pair => pair.Key.Contains("Key", StringComparison.OrdinalIgnoreCase) ||
            pair.Key.Contains("Secret", StringComparison.OrdinalIgnoreCase) || pair.Key.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value).Append("Current1!").ToArray();
        process = Process.Start(start) ?? throw new InvalidOperationException("Could not start owned Kestrel process.");
        stdout = process.StandardOutput.ReadToEndAsync(); stderr = process.StandardError.ReadToEndAsync();
        using var client = CreateClient();
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException($"Owned Kestrel process exited ({process.ExitCode}): {Sanitize(await stderr)}");
            }
            try { using var response = await client.GetAsync("/health"); if (response.IsSuccessStatusCode) return; }
            catch (HttpRequestException) { }
            await Task.Delay(100);
        }
        throw new TimeoutException("Owned Kestrel did not become healthy.");
    }

    public async Task StopAsync()
    {
        if (process is null) return;
        if (!process.HasExited) process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync();
        if (stdout is not null) diagnostics?.Invoke(Sanitize(await stdout));
        if (stderr is not null) diagnostics?.Invoke(Sanitize(await stderr));
        process.Dispose(); process = null;
    }

    private string Sanitize(string diagnostic)
    {
        foreach (var secret in secrets.Where(x => x.Length > 0)) diagnostic = diagnostic.Replace(secret, "[redacted]", StringComparison.Ordinal);
        diagnostic = Regex.Replace(diagnostic, @"https?://[^\s]+", "[redacted URI]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return Regex.Replace(diagnostic, @"eyJ[\w-]+\.[\w-]+\.[\w-]+", "[redacted JWT]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    public async ValueTask DisposeAsync()
    {
        Release(); await StopAsync(); forward.Dispose(); await gateway.StopAsync(); await gateway.DisposeAsync();
        // This unshared absolute path is generated and owned by this host instance.
        var resolved = Path.GetFullPath(ownedRoot);
        if (!string.Equals(Path.GetDirectoryName(resolved), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(resolved).StartsWith("rg-upload-timing-", StringComparison.Ordinal))
            throw new InvalidOperationException("Refusing to clean a timing directory outside its owned temporary root.");
        if (Directory.Exists(resolved)) Directory.Delete(resolved, recursive: true);
    }
}
