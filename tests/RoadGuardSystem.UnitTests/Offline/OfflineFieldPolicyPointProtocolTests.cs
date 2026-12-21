using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.Services.Offline;
using Xunit;

namespace RoadGuardSystem.UnitTests.Offline;

public sealed class OfflineFieldPolicyPointProtocolTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    [Theory]
    [InlineData("record", "POINT_RECORD")]
    [InlineData("source", "POINT_SOURCE")]
    [InlineData("assess", "POINT_ASSESSMENT")]
    [InlineData("start", "POINT_START")]
    [InlineData("finish", "POINT_FINISH")]
    [InlineData("submit", "POINT_SUBMISSION")]
    [InlineData("incident", "POINT_INCIDENT")]
    [InlineData("normal-referral", "POINT_NORMAL_REFERRAL")]
    public void PolicyVersionRequiresExplicitFiniteActionAndDoesNotReuseLegacyHash(string action, string kind)
    {
        var task = Guid.NewGuid(); var assignment = Guid.NewGuid(); var actor = Guid.NewGuid();
        var pointId = Guid.NewGuid(); var origin = action == "record" ? pointId : Guid.NewGuid();
        var body = action == "record" ? JsonSerializer.SerializeToElement(new
        { clientObservationId = pointId, assignmentId = assignment, flowVersion = 3, subjectKind = "ASSIGNED_DEFECT" }, Json)
            : JsonSerializer.SerializeToElement(new { originId = origin }, Json);
        var point = new OfflineFieldPointPayload(pointId, action, body, [], action is "start" or "finish" ? DateTimeOffset.UtcNow : null);
        OfflineFieldPolicyPointProtocol.ValidateShape(point, kind, origin, assignment);
        var hash = OfflineFieldPolicyPointProtocol.CoreHash(task, assignment, actor, point);
        Assert.NotEqual(OfflineFieldPointProtocol.CoreHash(task, assignment, actor, point), hash);
        var operation = new OfflineOperationInput(4, origin, origin, kind, actor, Guid.NewGuid(), Guid.NewGuid(),
            task, assignment, Convert.ToBase64String(new byte[8]), hash, [], null, Point: point);
        Assert.Equal(kind, OfflineWorkflowEngine.Describe(operation).Kind);
        Assert.Throws<ArgumentException>(() => OfflineWorkflowEngine.Describe(operation with { SchemaVersion = 3 }));
        Assert.Throws<ArgumentException>(() => OfflineFieldPolicyPointProtocol.Kind("review"));
    }

    [Fact]
    public void PolicyReferralRejectsCapturesOrClaimedExecutionTimeAndLegacyCannotAdmitIt()
    {
        var origin = Guid.NewGuid(); var assignment = Guid.NewGuid();
        var point = new OfflineFieldPointPayload(Guid.NewGuid(), "normal-referral",
            JsonSerializer.SerializeToElement(new { originId = origin }, Json), []);
        OfflineFieldPolicyPointProtocol.ValidateShape(point, "POINT_NORMAL_REFERRAL", origin, assignment);
        var capture = new OfflineFieldPointCapture(Guid.NewGuid(), "AFTER", new string('a', 64), "image/jpeg", 10, null);
        Assert.Throws<ArgumentException>(() => OfflineFieldPolicyPointProtocol.ValidateShape(point with { Captures = [capture] },
            "POINT_NORMAL_REFERRAL", origin, assignment));
        Assert.Throws<ArgumentException>(() => OfflineFieldPolicyPointProtocol.ValidateShape(point with { OccurredAt = DateTimeOffset.UtcNow },
            "POINT_NORMAL_REFERRAL", origin, assignment));
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.Kind("normal-referral"));
    }
}
