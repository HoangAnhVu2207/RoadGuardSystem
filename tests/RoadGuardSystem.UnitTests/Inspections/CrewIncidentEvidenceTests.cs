using System.Security.Cryptography;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.Services.Offline;
using Xunit;

namespace RoadGuardSystem.UnitTests.Inspections;

public sealed class CrewIncidentEvidenceTests
{
    [Fact]
    public void CurrentConditionAcceptsGpsAccuracyOfExactlySixtyMeters()
    {
        var operation = CurrentConditionOperation(60);

        Assert.Equal("CREW_TASK_CAPTURE", OfflineWorkflowEngine.Describe(operation).Kind);
        Assert.Equal(20 * 1024 * 1024, UploadAdmissionPolicy.MaximumBytes("CURRENT_CONDITION", "image/png"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(60.001)]
    public void CurrentConditionRequiresGpsWithinAccuracyLimit(double? accuracy)
    {
        Assert.Throws<ArgumentException>(() => OfflineWorkflowEngine.Describe(CurrentConditionOperation(accuracy)));
    }

    [Fact]
    public void BeforeLockAuthenticatesTheExactSetAndBoundResultWithoutFileReferences()
    {
        var scope = new CrewTaskBeforeLockScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2, Guid.NewGuid(),
            null, Guid.NewGuid(), null);
        var lockedAt = DateTimeOffset.Parse("2026-12-17T08:30:00+07:00");
        CrewTaskBeforeLockCapture[] captures = [
            new(Guid.NewGuid(), Guid.NewGuid(), new string('a', 64)),
            new(Guid.NewGuid(), Guid.NewGuid(), new string('b', 64)),
            new(Guid.NewGuid(), Guid.NewGuid(), new string('c', 64))
        ];
        using var keys = OfflineDeviceKeys.Generate(scope.CrewId, scope.DeviceId.ToString("D"));
        using var other = OfflineDeviceKeys.Generate(Guid.NewGuid(), Guid.NewGuid().ToString("D"));
        var signature = OfflinePackageAuthentication.SignClaim(CrewTaskBeforeLock.CanonicalClaim(scope, lockedAt, captures), keys);

        CrewTaskBeforeLock.Verify(scope, new(lockedAt.ToUniversalTime(), signature), captures.Reverse().ToArray(), keys.PublicKeys.SigningPublicKey);
        var altered = captures.ToArray();
        altered[0] = altered[0] with { SignedPayloadSha256 = new string('d', 64) };
        Assert.Throws<CryptographicException>(() => CrewTaskBeforeLock.Verify(scope, new(lockedAt, signature), altered, keys.PublicKeys.SigningPublicKey));
        Assert.Throws<CryptographicException>(() => CrewTaskBeforeLock.Verify(scope with { LocalDefectId = Guid.NewGuid() },
            new(lockedAt, signature), captures, keys.PublicKeys.SigningPublicKey));
        Assert.Throws<CryptographicException>(() => CrewTaskBeforeLock.Verify(scope with { ClientResultId = Guid.NewGuid() },
            new(lockedAt, signature), captures, keys.PublicKeys.SigningPublicKey));
        Assert.Throws<CryptographicException>(() => CrewTaskBeforeLock.Verify(scope with { Round = 3 },
            new(lockedAt, signature), captures, keys.PublicKeys.SigningPublicKey));
        Assert.Throws<CryptographicException>(() => CrewTaskBeforeLock.Verify(scope,
            new(lockedAt.AddTicks(1), signature), captures, keys.PublicKeys.SigningPublicKey));
        Assert.Throws<CryptographicException>(() => CrewTaskBeforeLock.Verify(scope, new(lockedAt, signature), captures, other.PublicKeys.SigningPublicKey));
        Assert.Throws<ArgumentException>(() => CrewTaskBeforeLock.CanonicalClaim(scope, lockedAt, [captures[0], captures[1], captures[1]]));
    }

    [Fact]
    public void BeforeLockCanonicalBytesMatchCrossPlatformFixture()
    {
        static Guid Id(int suffix) => Guid.Parse($"00000000-0000-0000-0000-{suffix:D12}");
        var scope = new CrewTaskBeforeLockScope(Id(1), Id(2), Id(3), Id(4), Id(5), Id(6), Id(7), Id(8),
            Id(9), 2, Id(10), null, Id(11), null);
        CrewTaskBeforeLockCapture[] captures =
        [
            new(Id(23), Id(33), new string('3', 64)),
            new(Id(22), Id(32), new string('2', 64)),
            new(Id(21), Id(31), new string('1', 64))
        ];
        var at = DateTimeOffset.Parse("2026-12-17T08:30:00+07:00");
        var bytes = CrewTaskBeforeLock.CanonicalClaim(scope, at, captures);

        Assert.Equal("C168B774FED02608AE85553FC667D3E7CD0EC71F8E1E34A3DB592DA30097140F",
            Convert.ToHexString(SHA256.HashData(bytes)));
    }

    [Theory]
    [InlineData(59.99, 60, true)]
    [InlineData(60, 60, true)]
    [InlineData(60.01, 60, false)]
    [InlineData(0, 60.01, false)]
    public void VerificationLocationRequiresBothSiteDistanceAndGpsAccuracy(double distance, double accuracy, bool valid)
    {
        // At the equator a longitude delta of distance / 111195.0802335329 degrees gives the named arc.
        var gps = new CrewResultGps(0, distance / 111195.0802335329, accuracy);
        Assert.Equal(valid, CrewResultRules.WithinEvidencePoint(gps, new(0, 0)));
    }

    private static OfflineOperationInput CurrentConditionOperation(double? accuracy)
    {
        var capture = new CrewTaskCaptureDeclaration(Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), Guid.NewGuid(),
            "CURRENT_CONDITION", DateTimeOffset.Parse("2026-12-17T08:30:00+07:00"), 10, 106, accuracy,
            "image/png", 1024, new string('a', 64));
        var originId = Guid.NewGuid();
        return new(3, originId, originId, "CREW_TASK_CAPTURE", Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "AQAAAAAAAAA=",
            OfflineWorkflowEngine.CrewCaptureCoreHash(capture), [], null, CrewCapture: capture);
    }
}
