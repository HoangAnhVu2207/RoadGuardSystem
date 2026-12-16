using System.Text.Json;
using RoadGuardSystem.API.Controllers;
using RoadGuardSystem.DTOs.Surveys;
using Xunit;

namespace RoadGuardSystem.ApiTests.Surveys;

public sealed class DroneMissionCommandTests
{
    [Fact]
    public void MovingRequestsAcrossTheRepositoryBoundaryPreservesExistingReceiptHashes()
    {
        var leg = Guid.NewGuid();
        var offer = new DroneMissionOffer(Guid.NewGuid(), Guid.NewGuid(), "geometry",
            [new(leg, 0m, 3000m, "strip")], [new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())], DateTimeOffset.UtcNow.AddDays(1));
        var response = new DroneMissionResponse("DECLINE", null, "Unavailable");
        var supplement = new DroneSupplementInput([leg], "Replace");
        var confirmation = new DroneStripConfirmationInput([Guid.NewGuid()]);
        var clip = new DroneClipInput(Guid.NewGuid(), "geometry", null, Guid.NewGuid());
        SamePayload(offer, offer.ToCommand());
        SamePayload(response, response.ToCommand());
        SamePayload(supplement, supplement.ToCommand());
        SamePayload(confirmation, confirmation.ToCommand());
        SamePayload(new { LegId = leg, Input = clip }, new { LegId = leg, Input = clip.ToCommand() });
        var invalid = offer with { Legs = [null!], VerificationTargets = null! };
        SamePayload(invalid, invalid.ToCommand());
    }

    private static void SamePayload(object original, object mapped)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(original, options), JsonSerializer.SerializeToUtf8Bytes(mapped, options));
    }
}
