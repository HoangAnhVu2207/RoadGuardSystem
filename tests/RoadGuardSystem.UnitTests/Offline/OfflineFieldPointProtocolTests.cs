using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.Services.Offline;
using Xunit;

namespace RoadGuardSystem.UnitTests.Offline;

public sealed class OfflineFieldPointProtocolTests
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
    public void FinitePointKindsKeepStablePointAndOriginalCommandIdentity(string action, string kind)
    {
        var point = Guid.NewGuid(); var origin = action == "record" ? point : Guid.NewGuid(); var assignment = Guid.NewGuid();
        var body = action == "record" ? JsonSerializer.SerializeToElement(new { clientObservationId = point, assignmentId = assignment }, Json)
            : JsonSerializer.SerializeToElement(new { originId = origin }, Json);
        var payload = new OfflineFieldPointPayload(point, action, body, [], action is "start" or "finish" ? DateTimeOffset.UtcNow : null);
        OfflineFieldPointProtocol.ValidateShape(payload, kind, origin, assignment);
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(payload, "FIELD_START", origin, assignment));
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(payload, kind, Guid.NewGuid(), assignment));
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.Kind("review"));
    }

    [Fact]
    public void WrongJsonIdentityTypeAndDuplicateCommandPropertiesAreRejectedWithoutCoercion()
    {
        var point = Guid.NewGuid(); var origin = Guid.NewGuid(); var assignment = Guid.NewGuid();
        using var duplicate = JsonDocument.Parse("{\"originId\":\"" + origin + "\",\"OriginId\":\"" + origin + "\"}");
        var payload = new OfflineFieldPointPayload(point, "start", duplicate.RootElement.Clone(), [], DateTimeOffset.UtcNow);
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(payload, "POINT_START", origin, assignment));
        using var numeric = JsonDocument.Parse("{\"originId\":1}");
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(payload with { Body = numeric.RootElement.Clone() }, "POINT_START", origin, assignment));
    }

    [Fact]
    public void CapturesAreBoundedDistinctAndTypedToTheActualPointStage()
    {
        var point = Guid.NewGuid(); var origin = Guid.NewGuid(); var assignment = Guid.NewGuid();
        var body = JsonSerializer.SerializeToElement(new { originId = origin }, Json);
        var capture = new OfflineFieldPointCapture(Guid.NewGuid(), "MEASUREMENT", new string('a', 64), "image/jpeg", 123, null);
        var assessment = new OfflineFieldPointPayload(point, "assess", body, [capture]);
        OfflineFieldPointProtocol.ValidateShape(assessment, "POINT_ASSESSMENT", origin, assignment);
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(assessment with { Captures = [capture, capture] }, "POINT_ASSESSMENT", origin, assignment));
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(assessment with { Captures = [capture with { Purpose = "AFTER" }] }, "POINT_ASSESSMENT", origin, assignment));
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(assessment with { Action = "finish" }, "POINT_FINISH", origin, assignment));
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(assessment with { Action = "submit" }, "POINT_SUBMISSION", origin, assignment));
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(assessment with { Captures = [capture with { SizeBytes = 0 }] }, "POINT_ASSESSMENT", origin, assignment));
    }
    [Theory]
    [InlineData("{\"source\":{\"grantId\":1,\"GrantId\":2}}")]
    [InlineData("{\"photos\":[{\"facts\":{\"lat\":1,\"LAT\":2}}]}")]
    public void NestedCommandAndCaptureFactsRejectAmbiguousProperties(string nested)
    {
        var origin = Guid.NewGuid(); var assignment = Guid.NewGuid();
        var body = JsonSerializer.SerializeToElement(new { originId = origin }, Json);
        var point = new OfflineFieldPointPayload(Guid.NewGuid(), "assess", body, []);
        using var parsed = JsonDocument.Parse(nested);
        var properties = parsed.RootElement.EnumerateObject().Select(x => $"{JsonSerializer.Serialize(x.Name)}:{x.Value.GetRawText()}");
        using var command = JsonDocument.Parse("{\"originId\":\"" + origin + "\"," + string.Join(",", properties) + "}");
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(point with { Body = command.RootElement.Clone() }, "POINT_ASSESSMENT", origin, assignment));
        var capture = new OfflineFieldPointCapture(Guid.NewGuid(), "MEASUREMENT", new string('a', 64), "image/jpeg", 10, null, parsed.RootElement.Clone());
        Assert.Throws<ArgumentException>(() => OfflineFieldPointProtocol.ValidateShape(point with { Captures = [capture] }, "POINT_ASSESSMENT", origin, assignment));
    }

    private static OfflineOperationInput RecordEnvelope()
    {
        var point = Guid.NewGuid(); var actor = Guid.NewGuid(); var assignment = Guid.NewGuid(); var task = Guid.NewGuid();
        var body = JsonSerializer.SerializeToElement(new { clientObservationId = point, assignmentId = assignment }, Json);
        var payload = new OfflineFieldPointPayload(point, "record", body, []);
        return new(3, point, point, "POINT_RECORD", actor, Guid.NewGuid(), Guid.NewGuid(), task, assignment,
            Convert.ToBase64String(new byte[8]), OfflineFieldPointProtocol.CoreHash(task, assignment, actor, payload), [], null, Point: payload);
    }

    [Fact]
    public void VersionedPointMappingKeepsExactBytesAndAnExplicitPointDescriptorOutsideNativeRepairScope()
    {
        var operation = RecordEnvelope();
        var descriptor = OfflineWorkflowEngine.Describe(operation);
        Assert.Equal(operation.Point!.PointId, descriptor.PointResourceId); Assert.Null(descriptor.RepairResourceId);
        var mapped = OfflineContractMapping.ToData(operation);
        Assert.Equal(JsonSerializer.Serialize(operation, Json), JsonSerializer.Serialize(mapped, Json));
        Assert.Equal(JsonSerializer.Serialize(descriptor, Json), JsonSerializer.Serialize(OfflineContractMapping.ToData(descriptor), Json));
        Assert.Equal(JsonSerializer.Serialize(operation, Json), JsonSerializer.Serialize(OfflineContractMapping.ToWire(mapped), Json));
        var json = JsonSerializer.SerializeToElement(descriptor, Json);
        Assert.Equal(operation.Point.PointId, OfflineFieldPointProtocol.DescriptorPointId(json));
    }

    [Fact]
    public void PointEnvelopeCannotUseLegacyVersionMixLegacyBodyOrChangeItsSignedCore()
    {
        var operation = RecordEnvelope();
        Assert.Throws<ArgumentException>(() => OfflineWorkflowEngine.Describe(operation with { SchemaVersion = 1 }));
        Assert.Throws<ArgumentException>(() => OfflineWorkflowEngine.Describe(operation with { Point = null }));
        Assert.Throws<ArgumentException>(() => OfflineWorkflowEngine.Describe(operation with { Repair = new(Guid.NewGuid(), "assessment") }));
        Assert.Throws<ArgumentException>(() => OfflineWorkflowEngine.Describe(operation with { CorePayloadHash = new string('f', 64) }));
        Assert.Throws<ArgumentException>(() => OfflineWorkflowEngine.Describe(operation with { Kind = "REPAIR_ASSESSMENT" }));
    }

}
