using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class CrewTasksController
{
    private sealed record PreparationTicket(Guid Id, CrewPreparation Scope, byte[] Key);
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private void SetCrewHeaders(CrewTaskResponse result)
    {
        if (result.Version is { } version) Response.Headers.ETag = $"\"{version}\"";
        if (result.Replayed) Response.Headers["Idempotency-Replayed"] = "true";
    }

    private static Dictionary<string, object?> CrewResponseFields(CrewTaskResponse result) =>
        JsonSerializer.SerializeToElement(result.Value, Wire).EnumerateObject()
            .ToDictionary(p => p.Name, p => (object?)p.Value);

    // The sealed ticket can survive a restart. Live assignment, registration, round and version
    // are checked in SQL on each access. No key is stored in the idempotency outcome.
    private IDataProtector PreparationProtector(Guid project, Guid task) =>
        HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(
            "RoadGuard.CrewPreparation.v1", User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? string.Empty, project.ToString("D"), task.ToString("D"));

    private string IssuePreparation(Guid project, Guid task, CrewPreparation scope) =>
        PreparationProtector(project, task).Protect(JsonSerializer.Serialize(
            new PreparationTicket(Guid.NewGuid(), scope, RandomNumberGenerator.GetBytes(32))));

    private PreparationTicket? ReadPreparation(Guid project, Guid task, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096) return null;
        try { return JsonSerializer.Deserialize<PreparationTicket>(PreparationProtector(project, task).Unprotect(value)); }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { return null; }
    }

    private bool TryPreparationHeader(Guid project, Guid task, out PreparationTicket? ticket)
    {
        ticket = null;
        if (!Request.Headers.TryGetValue("X-Crew-Preparation", out var header)) return true;
        ticket = header.Count == 1 ? ReadPreparation(project, task, header[0]) : null;
        return ticket is not null;
    }

    private IDataProtector ReceiptProtector(PreparationTicket ticket) =>
        HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("RoadGuard.CrewPreparation.Receipt.v1", ticket.Id.ToString("D"));

    private bool ValidReceipts(PreparationTicket ticket, CrewTaskAcceptInput input)
    {
        if (input.PreparedFiles is null) return false;
        var protector = ReceiptProtector(ticket);
        try
        {
            foreach (var file in input.PreparedFiles)
                if (file is null || file.Sha256 is not { Length: 64 } ||
                    file.Receipt is not { Length: > 0 and < 1024 } ||
                    protector.Unprotect(file.Receipt) != $"{file.FileId:D}:{file.Sha256}")
                    return false;
            return true;
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return false; }
    }

    private async Task<IActionResult> EncryptPreparedEvidenceAsync(Guid id, CrewTaskEvidenceContent file, Stream content,
        PreparationTicket ticket, CancellationToken ct)
    {
        if (file.SizeBytes is < 1 or > UploadAdmissionPolicy.PhotoMaxBytes)
            return Error(409, "preparation_invalid");
        var bytes = new byte[(int)file.SizeBytes];
        try
        {
            await content.ReadExactlyAsync(bytes, ct);
            if (await content.ReadAsync(new byte[1], ct) != 0 ||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(file.ChecksumSha256)))
                return Error(409, "preparation_invalid");

            // Wire layout: 12-byte nonce, ciphertext, 16-byte authentication tag.
            var sealedBytes = new byte[bytes.Length + 28];
            RandomNumberGenerator.Fill(sealedBytes.AsSpan(0, 12));
            using var cipher = new AesGcm(ticket.Key, 16);
            cipher.Encrypt(sealedBytes.AsSpan(0, 12), bytes, sealedBytes.AsSpan(12, bytes.Length),
                sealedBytes.AsSpan(12 + bytes.Length, 16));
            var digest = Convert.ToHexString(SHA256.HashData(sealedBytes)).ToLowerInvariant();
            Response.Headers["X-Crew-Receipt"] = ReceiptProtector(ticket).Protect($"{id:D}:{digest}");
            return File(sealedBytes, "application/octet-stream");
        }
        catch (FormatException) { return Error(409, "preparation_invalid"); }
        catch (EndOfStreamException) { return Error(409, "preparation_incomplete"); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
