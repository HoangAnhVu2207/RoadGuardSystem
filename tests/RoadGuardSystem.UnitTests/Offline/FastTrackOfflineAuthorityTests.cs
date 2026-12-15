using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Services.Offline;
using RoadGuardSystem.DTOs.Offline;
using Xunit;

namespace RoadGuardSystem.UnitTests.Offline;

public sealed class FastTrackOfflineAuthorityTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset IssuedAt = new(2026, 12, 10, 1, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(48, 72, 48)]
    [InlineData(7, 72, 7)]
    [InlineData(48, 11, 11)]
    public void WindowUsesEarliestExecutionLimit(int dueHours, int entitlementHours, int executionHours)
    {
        var expiry = FastTrackPolicyTime.ExecutionDeadline(IssuedAt.AddHours(dueHours),
            IssuedAt.AddHours(entitlementHours));
        Assert.Equal(IssuedAt.AddHours(executionHours), expiry);
        Assert.Equal(expiry.AddHours(72), FastTrackOfflineAuthority.SyncDeadline(expiry));
    }

    [Fact]
    public void SnapshotOptInDoesNotChangeLegacyReceiptFingerprintShape()
    {
        var device = Guid.NewGuid();
        var task = Guid.NewGuid();
        var legacy = Assert.IsType<OfflineSnapshotData>(OfflineContractMapping.ToData("snapshot-create",
            new OfflineSnapshotInput(device, task)));
        var wire = JsonSerializer.SerializeToElement(legacy, Json);
        Assert.Equal(2, wire.EnumerateObject().Count());
        Assert.Equal(device, wire.GetProperty("deviceRegistrationId").GetGuid());
        Assert.Equal(task, wire.GetProperty("taskId").GetGuid());

        var optIn = JsonSerializer.Deserialize<OfflineSnapshotInput>(
            JsonSerializer.Serialize(new { deviceRegistrationId = device, taskId = task, prepareFastTrackOffline = true }, Json), Json);
        var optedInData = Assert.IsType<OfflineSnapshotData>(OfflineContractMapping.ToData("snapshot-create", optIn));
        Assert.True(JsonSerializer.SerializeToElement(optedInData, Json).GetProperty("prepareFastTrackOffline").GetBoolean());
    }

    [Fact]
    public void StoredAuthorityCannotUseAnotherSnapshotOrDevice()
    {
        var expiry = IssuedAt.AddHours(24);
        var authority = new FastTrackOfflineAuthority(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new string('a', 64), "checklist", "location", Guid.NewGuid(), new string('b', 64),
            IssuedAt, expiry, FastTrackOfflineAuthority.SyncDeadline(expiry));
        var bytes = JsonSerializer.Serialize(new { fastTrackOfflineAuthority = authority }, Json);
        OfflineTaskSnapshot Snapshot(Guid snapshotId, Guid device) => OfflineTaskSnapshot.Capture(snapshotId,
            authority.ProjectId, authority.TaskId, authority.AssignmentId, authority.CrewId, device,
            Convert.ToBase64String(new byte[8]), new string('c', 64), bytes, IssuedAt);

        Assert.Equal(authority, FastTrackOfflineAuthority.Read(Snapshot(authority.SnapshotId, authority.DeviceRegistrationId)));
        Assert.Throws<OfflineAdmissionRejectedException>(
            () => FastTrackOfflineAuthority.Read(Snapshot(Guid.NewGuid(), authority.DeviceRegistrationId)));
        Assert.Throws<OfflineAdmissionRejectedException>(
            () => FastTrackOfflineAuthority.Read(Snapshot(authority.SnapshotId, Guid.NewGuid())));
    }
}
