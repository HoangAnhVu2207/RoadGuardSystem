using System.Text.Json;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class ProjectFastTrackPolicyRulesTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] Codes =
        ["ALLIGATOR_CRACK", "LONGITUDINAL_CRACK", "OBLIQUE_CRACK", "POTHOLE", "REPAIR_PATCH", "TRANSVERSE_CRACK"];
    private static readonly string[] PotholeCheckIds = ["LOCALIZED", "BASE_SOUND", "NO_JOINT_DAMAGE", "SAFE", "METHOD_READY"];
    private static readonly string[] CrackCheckIds = ["SINGLE", "NO_SPALL", "NO_STEP", "STABLE", "TREATMENT_NEEDED", "SAFE"];
    private static readonly ProjectFastTrackPolicyRule Pothole = new("POTHOLE", "CONDITIONAL", CheckIds: PotholeCheckIds,
        MethodRef: "patch", MaxLengthMm: 500, MaxWidthMm: 300, MaxDepthMm: 40, MaxVolumeM3: "0.006000000");
    private static readonly ProjectFastTrackPolicyRule Crack = new("LONGITUDINAL_CRACK", "CONDITIONAL",
        MaxOpeningMmExclusive: "3.00", CheckIds: CrackCheckIds, MethodRef: "seal");

    [Fact]
    public void DraftRequiresExactlySixDistinctCanonicalRules()
    {
        var complete = Draft();
        Assert.Null(ProjectFastTrackPolicyRules.ValidateDraft(complete));
        Assert.Equal("invalid_policy", ProjectFastTrackPolicyRules.ValidateDraft(complete with { Rules = complete.Rules.Skip(1).ToArray() }));
        Assert.Equal("invalid_policy", ProjectFastTrackPolicyRules.ValidateDraft(complete with
            { Rules = [.. complete.Rules.Skip(1), complete.Rules[^1]] }));
        Assert.Equal("invalid_policy", ProjectFastTrackPolicyRules.ValidateDraft(complete with
            { Rules = [.. complete.Rules, new("OTHER", "NORMAL_ONLY")] }));
        Assert.Equal("invalid_policy", ProjectFastTrackPolicyRules.ValidateDraft(complete with
            { Rules = [.. complete.Rules.Skip(1), new("OTHER", "NORMAL_ONLY")] }));
    }

    [Fact]
    public void PublicationDistinguishesMissingActiveCatalogCodeFromMissingPolicyRule()
    {
        var draft = Draft();
        Assert.Equal("catalog_mismatch", ProjectFastTrackPolicyRules.ValidateForPublication(draft, Codes.Skip(1)));
        Assert.Equal("policy_incomplete", ProjectFastTrackPolicyRules.ValidateForPublication(
            draft with { Rules = draft.Rules.Skip(1).ToArray() }, Codes));
        Assert.Null(ProjectFastTrackPolicyRules.ValidateForPublication(draft, [.. Codes, "Historical"]));
    }

    [Fact]
    public void ConditionalPolicyRequiresApplicableBoundsRealMethodAndUniqueChecklist()
    {
        Assert.Equal("invalid_policy", ValidatePothole(Pothole with { MethodRef = "missing" }));
        Assert.Equal("invalid_policy", ValidatePothole(Pothole with { MaxDepthMm = null }));
        Assert.Equal("invalid_policy", ValidatePothole(Pothole with { MaxOpeningMmExclusive = "3.00" }));
        Assert.Equal("invalid_policy", ValidatePothole(Pothole with { MaxVolumeM3 = "0.0059999991" }));
        Assert.Equal("invalid_policy", ValidatePothole(Pothole with { CheckIds = [] }));
        Assert.Equal("invalid_policy", ValidatePothole(Pothole with { CheckIds = ["SAFE", "SAFE"] }));
        Assert.Equal("invalid_policy", ValidatePothole(Pothole with { CheckIds = ["LOCALIZED"] }));
        var draft = Draft();
        Assert.Equal("invalid_policy", ProjectFastTrackPolicyRules.ValidateDraft(draft with { Methods = [.. draft.Methods, draft.Methods[0]] }));
    }

    [Theory]
    [InlineData("ALLIGATOR_CRACK")]
    [InlineData("OBLIQUE_CRACK")]
    [InlineData("REPAIR_PATCH")]
    public void PolicyCannotEnableConditionalRepairForExcludedKinds(string code)
    {
        var draft = Draft();
        Assert.Equal("invalid_policy", ProjectFastTrackPolicyRules.ValidateDraft(WithRule(draft, Crack with { Code = code })));
        Assert.False(ProjectFastTrackPolicyRules.Evaluate(Revision(draft), code, new(LengthM: "1.20", MaxOpeningMm: "2.99",
            Checklist: Checks(CrackCheckIds))).Eligible);
    }

    [Theory]
    [InlineData(500, 300, 40, "0.006000000", true, "PASS", "0.006000000")]
    [InlineData(501, 100, 10, "0.006000000", false, "LENGTH", "0.000501000")]
    [InlineData(400, 301, 10, "0.006000000", false, "WIDTH", "0.001204000")]
    [InlineData(200, 100, 41, "0.006000000", false, "DEPTH", "0.000820000")]
    [InlineData(500, 300, 40, "0.005999999", false, "VOLUME", "0.006000000")]
    [InlineData(0, 100, 10, "0.006000000", false, "INPUT", null)]
    [InlineData(-1, 100, 10, "0.006000000", false, "INPUT", null)]
    [InlineData(200, 100, null, "0.006000000", false, "INPUT", null)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, "0.006000000", false, "LENGTH", "9903520300447984150.353281023")]
    public void PotholeUsesExactGeometryAndIndependentBounds(int? length, int? width, int? depth, string limit,
        bool eligible, string reason, string? volume)
    {
        var rule = Pothole with { MaxVolumeM3 = limit };
        var result = ProjectFastTrackPolicyRules.Evaluate(Revision(WithRule(Draft(), rule)), "POTHOLE",
            new(length, width, depth, Checklist: Checks(PotholeCheckIds)));
        Assert.Equal(eligible, result.Eligible);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(volume, result.VolumeM3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void FalseOrUnknownChecklistFailsEvenWhenMeasurementsPass(bool? baseSound)
    {
        var checklist = Checks(PotholeCheckIds);
        checklist["BASE_SOUND"] = baseSound;
        var result = ProjectFastTrackPolicyRules.Evaluate(Revision(Draft()), "POTHOLE", new(200, 100, 10, Checklist: checklist));
        Assert.False(result.Eligible);
        Assert.Equal("CHECKLIST", result.Reason);
        Assert.Equal("0.000200000", result.VolumeM3);
    }

    [Fact]
    public void SubmittedVolumeDoesNotOverrideDerivedVolume()
    {
        var result = ProjectFastTrackPolicyRules.Evaluate(Revision(Draft()), "POTHOLE",
            new(500, 300, 40, VolumeM3: "0.000001000", Checklist: Checks(PotholeCheckIds)));
        Assert.False(result.Eligible);
        Assert.Equal("VOLUME_MISMATCH", result.Reason);
        Assert.Equal("0.006000000", result.VolumeM3);
    }

    [Theory]
    [InlineData("2.99", true)]
    [InlineData("3.00", false)]
    [InlineData("0", false)]
    [InlineData("2,99", false)]
    public void CrackOpeningMustBePositiveAndBelowExclusiveBound(string opening, bool eligible)
    {
        var result = ProjectFastTrackPolicyRules.Evaluate(Revision(Draft()), "LONGITUDINAL_CRACK",
            new(LengthM: "1.20", MaxOpeningMm: opening, Checklist: Checks(CrackCheckIds)));
        Assert.Equal(eligible, result.Eligible);
        Assert.Null(result.VolumeM3);
    }

    [Fact]
    public void PoliciesWithoutThePinnedDefectRuleOrChecklistCannotAuthorizeFastTrack()
    {
        Assert.False(ProjectFastTrackPolicyRules.Evaluate(Revision(Draft()), "POTHOLE", new(500, 300, 40)).Eligible);
        Assert.False(ProjectFastTrackPolicyRules.Evaluate(Revision(Draft()), "OTHER",
            new(500, 300, 40, Checklist: Checks(PotholeCheckIds))).Eligible);
        var draft = WithRule(Draft(), new("POTHOLE", "NORMAL_ONLY"));
        Assert.False(ProjectFastTrackPolicyRules.Evaluate(Revision(draft), "POTHOLE",
            new(500, 300, 40, Checklist: Checks(PotholeCheckIds))).Eligible);
    }

    [Fact]
    public void WireUsesStringDecimalsSkipsAbsentRulePropertiesAndRequiresBaseRevision()
    {
        var definition = Draft();
        var request = new ProjectFastTrackPolicyDraftRequest(definition.BaseRevisionId, definition.Rules,
            definition.Methods, definition.ValidUntil);
        var json = JsonSerializer.Serialize(request, WebJson);
        using var document = JsonDocument.Parse(json);
        var rules = document.RootElement.GetProperty("rules");
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("baseRevisionId").ValueKind);
        Assert.False(rules[0].TryGetProperty("maxVolumeM3", out _));
        Assert.Equal("0.006000000", rules[3].GetProperty("maxVolumeM3").GetString());
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ProjectFastTrackPolicyDraftRequest>(
            """{"rules":[],"methods":[]}""", WebJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ProjectFastTrackPolicyPublishRequest>(
            """{"reason":"publish","unexpected":true}""", WebJson));
    }

    private static ProjectFastTrackPolicyDefinition Draft() => new(null,
        [new("ALLIGATOR_CRACK", "NORMAL_ONLY"), Crack, new("OBLIQUE_CRACK", "NORMAL_ONLY"), Pothole,
         new("REPAIR_PATCH", "OBSERVE"), Crack with { Code = "TRANSVERSE_CRACK" }],
        [new("patch", "Approved patch method"), new("seal", "Approved sealing method")], ValidUntil: null);

    private static ProjectFastTrackPolicyDefinition WithRule(ProjectFastTrackPolicyDefinition request, ProjectFastTrackPolicyRule replacement)
        => request with { Rules = request.Rules.Select(r => r.Code == replacement.Code ? replacement : r).ToArray() };

    private static string? ValidatePothole(ProjectFastTrackPolicyRule rule)
        => ProjectFastTrackPolicyRules.ValidateDraft(WithRule(Draft(), rule));

    private static ProjectFastTrackPolicyRevision Revision(ProjectFastTrackPolicyDefinition draft)
        => new(Guid.NewGuid(), 1, DateTimeOffset.UnixEpoch, draft.Rules, draft.Methods, draft.ValidUntil);

    private static Dictionary<string, bool?> Checks(IEnumerable<string> keys)
        => keys.ToDictionary(key => key, _ => (bool?)true);
}
