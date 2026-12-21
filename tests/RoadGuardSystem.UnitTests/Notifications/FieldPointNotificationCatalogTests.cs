using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Services.Messaging;
using Xunit;

namespace RoadGuardSystem.UnitTests.Notifications;

public sealed class FieldPointNotificationCatalogTests
{
    [Theory]
    [InlineData("field.point.submitted.v1", "SUBMITTED", NotificationRecipientStrategy.ProjectManager)]
    [InlineData("field.point.supplement_requested.v1", "SUPPLEMENT", NotificationRecipientStrategy.AssignedCrew)]
    [InlineData("field.point.stopped.v1", "STOPPED", NotificationRecipientStrategy.AssignedCrew)]
    [InlineData("field.point.incident.v1", "INCIDENT", NotificationRecipientStrategy.ProjectManager)]
    [InlineData("field.point.result_rejected.v1", "RESULT_REJECTED", NotificationRecipientStrategy.AssignedCrew)]
    [InlineData("field.point.disposition.v1", "DISPOSITION", NotificationRecipientStrategy.AssignedCrew)]
    [InlineData("field.point.confirmed.v1", "CONFIRMED", NotificationRecipientStrategy.Supervisor)]
    public void RegisteredPointEventsRequireTheirRealImmutableRevisionAndPreserveRecipientRole(string message, string kind,
        NotificationRecipientStrategy recipient)
    {
        var id = Guid.NewGuid(); var at = DateTimeOffset.UtcNow;
        var source = new H6StoredEvent(1, id, kind, Guid.NewGuid(), "FieldRepairPoint", Guid.NewGuid(), id, at, id,
            kind is "SUPPLEMENT" or "RESULT_REJECTED" or "DISPOSITION" or "STOPPED" ? Guid.NewGuid() : null);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        H6DispatchPlan Parse(H6StoredEvent value) => H6NotificationCatalog.Parse(id, message, at, JsonSerializer.Serialize(value, options));
        var plan = Parse(source);
        Assert.False(plan.AuditOnly);
        Assert.Equal(recipient, plan.Envelope!.RecipientStrategy);
        Assert.Equal(message, plan.Envelope.MessageType);
        Assert.Throws<H6NotificationProtocolException>(() => Parse(source with { SourceRevisionId = Guid.NewGuid() }));
        Assert.Throws<H6NotificationProtocolException>(() => Parse(source with { OriginEventId = Guid.NewGuid() }));
        Assert.Throws<H6NotificationProtocolException>(() => Parse(source with { SourceKind = "FieldTask" }));
        Assert.Throws<H6NotificationProtocolException>(() => Parse(source with { ResponsibleUserId = kind is "SUPPLEMENT" or "RESULT_REJECTED" or "DISPOSITION" or "STOPPED" ? null : Guid.NewGuid() }));
    }
    [Theory]
    [InlineData("REVIEWED")]
    [InlineData("CORRECTED")]
    public void SourceDecisionsNotifyOnlyTheOriginalCrewWithTheActualImmutableEntry(string action)
    {
        var id = Guid.NewGuid(); var at = DateTimeOffset.UtcNow;
        var source = new H6StoredEvent(1, id, action, Guid.NewGuid(), "FieldObservation", Guid.NewGuid(), id, at, id, Guid.NewGuid());
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        H6DispatchPlan Parse(H6StoredEvent value) => H6NotificationCatalog.Parse(id, "field.observation.reviewed.v1", at,
            JsonSerializer.Serialize(value, options));
        var plan = Parse(source);
        Assert.Equal(NotificationRecipientStrategy.AssignedCrew, plan.Envelope!.RecipientStrategy);
        Assert.Equal("field.observation.reviewed.v1", plan.Envelope.MessageType);
        Assert.Throws<H6NotificationProtocolException>(() => Parse(source with { ResponsibleUserId = null }));
        Assert.Throws<H6NotificationProtocolException>(() => Parse(source with { SourceRevisionId = Guid.NewGuid() }));
        Assert.Throws<H6NotificationProtocolException>(() => Parse(source with { SourceKind = "FieldRepairPoint" }));
    }
}
