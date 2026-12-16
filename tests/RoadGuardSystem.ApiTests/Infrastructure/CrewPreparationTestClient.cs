using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.Repositories.Storage;
using Xunit;

namespace RoadGuardSystem.ApiTests.Infrastructure;

internal sealed class CrewPreparationTestClient
{
    internal sealed record Ack(Guid FileId, string Sha256, string Receipt);
    internal sealed record Acceptance(Guid AssignmentId, Guid DeviceId, string PreparationToken, Ack[] PreparedFiles);
    private readonly List<(Guid Id, string Url, byte[] Bytes)> _stored = [];
    internal Acceptance Request { get; private set; } = null!;
    internal Ack[] Files => Request.PreparedFiles;

    internal static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();
    internal static void UseStorage(IServiceCollection services) => services.AddSingleton<IUploadObjectStorage>(new TestImages());

    internal static void UseStorage(IServiceCollection services, IReadOnlyDictionary<Guid, byte[]> files) =>
        services.AddSingleton<IUploadObjectStorage>(new TestImages(files));

    internal static async Task<CrewPreparationTestClient> Download(HttpClient crew, string task, Guid assignment, Guid device)
    {
        var client = new CrewPreparationTestClient();
        using var response = await crew.GetAsync($"{task}/bundle?assignmentId={assignment}&deviceId={device}");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var data = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("OFFERED", data.GetProperty("task").GetProperty("state").GetString());
        Assert.False(data.TryGetProperty("activationKey", out _));
        Assert.Equal(JsonValueKind.Null, data.GetProperty("snapshotId").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("timeAnchorId").ValueKind);
        var ticket = data.GetProperty("preparationToken").GetString()!;
        var acks = new List<Ack>();
        foreach (var id in data.GetProperty("evidenceRefs").EnumerateArray().Select(x => x.GetProperty("fileId").GetGuid()).Distinct())
        {
            using var metadata = await Read(crew, $"{task}/evidence/{id}", ticket);
            metadata.EnsureSuccessStatusCode();
            var url = (await metadata.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("contentUrl").GetString()!;
            using var file = await Read(crew, url, ticket);
            file.EnsureSuccessStatusCode();
            var encrypted = await file.Content.ReadAsByteArrayAsync();
            Assert.Equal("application/octet-stream", file.Content.Headers.ContentType!.MediaType);
            Assert.Equal(44, encrypted.Length);
            client._stored.Add((id, url, encrypted));
            acks.Add(new(id, Hash(encrypted), Assert.Single(file.Headers.GetValues("X-Crew-Receipt"))));
        }
        client.Request = new(assignment, device, ticket, acks.ToArray());
        return client;
    }

    private static async Task<HttpResponseMessage> Read(HttpClient crew, string url, string ticket)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Crew-Preparation", ticket);
        return await crew.SendAsync(request);
    }

    internal Task<HttpResponseMessage> ReadFirstAgain(HttpClient crew) => Read(crew, _stored[0].Url, Request.PreparationToken);

    internal void Verify(JsonElement result)
    {
        using var aes = new AesGcm(result.GetProperty("activationKey").GetBytesFromBase64(), 16);
        foreach (var (id, _, bytes) in _stored)
        {
            var plain = new byte[bytes.Length - 28];
            aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(12, plain.Length), bytes.AsSpan(bytes.Length - 16), plain);
            Assert.Equal(id.ToByteArray(), plain);
        }
    }

    private sealed class TestImages(IReadOnlyDictionary<Guid, byte[]>? files = null) : IUploadObjectStorage
    {
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct)
        {
            var id = Guid.ParseExact(key.Split('/').Last(), "N");
            return Task.FromResult<Stream>(new MemoryStream(files?.GetValueOrDefault(id) ?? id.ToByteArray()));
        }
        public Task<string> InitiateAsync(string key, string type, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<PresignedUploadPart>> PresignPartsAsync(string key, string upload,
            IReadOnlyList<int> parts, DateTimeOffset until, CancellationToken ct) => throw new NotSupportedException();
        public Task<UploadObjectVerification> CompleteAndVerifyAsync(string key, string upload,
            IReadOnlyList<CompletedStoragePart> parts, CancellationToken ct) => throw new NotSupportedException();
    }
}
