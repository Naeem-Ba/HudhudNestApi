using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Lookups.Entities;
using Xunit;

namespace HudhudNestApi.Application.Tests.Locations;

public sealed class LocationApprovalPolicyTests
{
    private static readonly LocationPolicySettings Settings = new();

    private static Location Place(int id, LocationType type, string ar, string en, int? parent = null) => new()
    {
        Id = id,
        Type = type,
        NameAr = ar,
        NameEn = en,
        OfficialName = ar,
        ParentLocationId = parent,
        ApprovalStatus = LocationApprovalStatus.Approved,
        IsActive = true
    };

    private static readonly Location Damascus = Place(2, LocationType.Governorate, "دمشق", "Damascus", 1);
    private static readonly Location City = Place(3, LocationType.City, "دمشق", "Damascus City", 2);
    private static readonly Location Mazzeh = Place(4, LocationType.Neighborhood, "المزة", "Mazzeh", 3);

    private static List<Location> Chain => new() { Damascus, City, Mazzeh };

    private static ProviderEvidence StreetEvidence(string name = "Baghdad Street", string state = "Damascus Governorate", string suburb = "Mazzeh") =>
        new("nominatim", "W123", "Street", name, 33.5m, 36.3m, new[]
        {
            new MapChainItemDto("Governorate", state, null),
            new MapChainItemDto("Neighborhood", suburb, null),
            new MapChainItemDto("Street", name, null)
        });

    private static ApprovalInput StreetInput(
        string name = "Baghdad Street", ProviderEvidence? evidence = null, bool noEvidence = false,
        IReadOnlyList<Location>? exact = null, IReadOnlyList<(Location, double)>? similar = null, int autoToday = 0) =>
        new(LocationType.Street, name, Mazzeh, Chain, exact ?? Array.Empty<Location>(),
            similar ?? Array.Empty<(Location, double)>(), noEvidence ? null : evidence ?? StreetEvidence(), true, autoToday);

    [Fact]
    public void VerifiedStreet_AgreeingWithTheChosenArea_IsApprovedAutomatically()
    {
        var decision = LocationApprovalPolicy.Evaluate(StreetInput(), Settings);

        Assert.Equal(ApprovalOutcome.AutoApprove, decision.Outcome);
        Assert.Equal(ApprovalCodes.AutoStreetVerified, decision.Code);
        Assert.True(decision.Score >= Settings.StreetAutoApprovalMinScore);
        Assert.All(decision.Checks, c => Assert.True(c.Passed, c.Name));
    }

    [Theory]
    [InlineData(LocationType.Governorate)]
    [InlineData(LocationType.City)]
    [InlineData(LocationType.District)]
    [InlineData(LocationType.Neighborhood)]
    public void AdministrativeLevels_AlwaysGoToReview_EvenWithPerfectEvidence(LocationType type)
    {
        var parent = type == LocationType.Neighborhood ? City : Damascus;
        var parentChain = type == LocationType.Neighborhood ? new List<Location> { Damascus, City } : new List<Location> { Damascus };
        if (type == LocationType.Governorate) { parent = Place(1, LocationType.Country, "سوريا", "Syria"); parentChain = new() { parent }; }
        if (type == LocationType.City && parent.Type == LocationType.Governorate) { }

        var input = new ApprovalInput(type, "اسم جديد", parent, parentChain, Array.Empty<Location>(),
            Array.Empty<(Location, double)>(), new ProviderEvidence("nominatim", "N1", type.ToString(), "اسم جديد", 1, 1, Array.Empty<MapChainItemDto>()), true, 0);

        var decision = LocationApprovalPolicy.Evaluate(input, Settings);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.AdministrativeLevel, decision.Code);
    }

    [Fact]
    public void StreetTypedWithoutAVerifiedMapResult_GoesToReview()
    {
        var decision = LocationApprovalPolicy.Evaluate(StreetInput(noEvidence: true), Settings);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.UnverifiedSource, decision.Code);
    }

    [Fact]
    public void ProviderAddressInADifferentGovernorate_IsAConflictAndGoesToReview()
    {
        var decision = LocationApprovalPolicy.Evaluate(StreetInput(evidence: StreetEvidence(state: "Aleppo Governorate")), Settings);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.ParentConflict, decision.Code);
    }

    [Fact]
    public void ProviderAddressInADifferentNeighborhood_IsAConflictAndGoesToReview()
    {
        var decision = LocationApprovalPolicy.Evaluate(StreetInput(evidence: StreetEvidence(suburb: "Kafr Sousa")), Settings);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.ParentConflict, decision.Code);
    }

    [Fact]
    public void ArabicProviderNames_AreMatchedAgainstTheChosenArea()
    {
        var evidence = StreetEvidence(name: "شارع بغداد", state: "محافظة دمشق", suburb: "المزة");

        var decision = LocationApprovalPolicy.Evaluate(StreetInput(name: "شارع بغداد", evidence: evidence), Settings);

        Assert.Equal(ApprovalOutcome.AutoApprove, decision.Outcome);
    }

    [Fact]
    public void ExactDuplicate_IsReportedAsDuplicateOfTheExistingPlace()
    {
        var existing = Place(50, LocationType.Street, "شارع بغداد", "Baghdad Street", 4);

        var decision = LocationApprovalPolicy.Evaluate(StreetInput(exact: new[] { existing }), Settings);

        Assert.Equal(ApprovalOutcome.Duplicate, decision.Outcome);
        Assert.Equal(50, decision.DuplicateOfLocationId);
    }

    [Fact]
    public void VerySimilarStreet_IsNeverApprovedAutomatically()
    {
        var neighbour = Place(51, LocationType.Street, "Baghdad Str", "Baghdad Str", 4);

        var decision = LocationApprovalPolicy.Evaluate(StreetInput(similar: new[] { (neighbour, 0.93) }), Settings);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.PossibleDuplicate, decision.Code);
        Assert.Equal(51, decision.DuplicateOfLocationId);
    }

    [Fact]
    public void SimilarityBelowTheThreshold_DoesNotBlockApproval()
    {
        var other = Place(52, LocationType.Street, "Hamra", "Hamra", 4);

        var decision = LocationApprovalPolicy.Evaluate(StreetInput(similar: new[] { (other, 0.62) }), Settings);

        Assert.Equal(ApprovalOutcome.AutoApprove, decision.Outcome);
    }

    [Fact]
    public void TypedNameDifferingFromTheMapName_GoesToReview()
    {
        var decision = LocationApprovalPolicy.Evaluate(StreetInput(name: "Totally Different Road"), Settings);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.NameMismatch, decision.Code);
    }

    [Fact]
    public void MapResultThatIsNotAStreet_GoesToReview()
    {
        var evidence = StreetEvidence() with { Type = "Neighborhood" };

        var decision = LocationApprovalPolicy.Evaluate(StreetInput(evidence: evidence), Settings);

        Assert.Equal(ApprovalCodes.NotAStreet, decision.Code);
        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
    }

    [Fact]
    public void AutoApprovalSwitchedOff_SendsEverythingToReview()
    {
        var off = new LocationPolicySettings { StreetAutoApprovalEnabled = false };

        var decision = LocationApprovalPolicy.Evaluate(StreetInput(), off);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.AutoApprovalOff, decision.Code);
    }

    [Fact]
    public void HigherThreshold_CanTurnAnApprovalIntoAReview()
    {
        // The only chain level the map confirms is the governorate; with a stricter bar that is not enough.
        var evidence = StreetEvidence() with { Chain = new[] { new MapChainItemDto("Street", "Baghdad Street", null) } };
        var strict = new LocationPolicySettings { StreetAutoApprovalMinScore = 0.95m };

        var decision = LocationApprovalPolicy.Evaluate(StreetInput(evidence: evidence), strict);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.LowConfidence, decision.Code);
    }

    [Fact]
    public void DailyAutomaticApprovalLimit_IsEnforcedPerUser()
    {
        var decision = LocationApprovalPolicy.Evaluate(StreetInput(autoToday: Settings.MaxAutoApprovalsPerUserPerDay), Settings);

        Assert.Equal(ApprovalOutcome.Review, decision.Outcome);
        Assert.Equal(ApprovalCodes.DailyAutoLimit, decision.Code);
    }

    [Fact]
    public void ParentThatIsInactive_IsRefused()
    {
        var archived = Place(9, LocationType.Neighborhood, "قديم", "Old", 3);
        archived.IsArchived = true;
        var input = StreetInput() with { Parent = archived };

        var decision = LocationApprovalPolicy.Evaluate(input, Settings);

        Assert.Equal(ApprovalOutcome.Reject, decision.Outcome);
        Assert.Equal(ApprovalCodes.InvalidParent, decision.Code);
    }

    [Fact]
    public void ChildThatDoesNotRankBelowItsParent_IsRefused()
    {
        var input = new ApprovalInput(LocationType.District, "حي", Mazzeh, Chain, Array.Empty<Location>(), Array.Empty<(Location, double)>(), null, false, 0);

        var decision = LocationApprovalPolicy.Evaluate(input, Settings);

        Assert.Equal(ApprovalOutcome.Reject, decision.Outcome);
        Assert.Equal(ApprovalCodes.BadHierarchy, decision.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a")]
    [InlineData("12345")]
    [InlineData("http://spam.example")]
    [InlineData("<script>")]
    public void UnusableNames_AreRefusedWithoutLookingAtAnythingElse(string name)
    {
        var decision = LocationApprovalPolicy.Evaluate(StreetInput(name: name), Settings);

        Assert.Equal(ApprovalOutcome.Reject, decision.Outcome);
        Assert.Equal(ApprovalCodes.NameInvalid, decision.Code);
    }

    [Fact]
    public void EveryDecisionRecordsTheChecksItRan()
    {
        var decision = LocationApprovalPolicy.Evaluate(StreetInput(noEvidence: true), Settings);

        Assert.Contains(decision.Checks, c => c.Name == "name");
        Assert.Contains(decision.Checks, c => c.Name == "parent");
        Assert.Contains(decision.Checks, c => c.Name == "source" && !c.Passed);
    }

    // ---- hierarchy rule on the entity (the database enforces the same with a trigger) ----

    [Fact]
    public void EnsureValidParent_AllowsSkippedLevels()
    {
        Location.EnsureValidParent(LocationType.District, Damascus);      // governorate -> district, no city
        Location.EnsureValidParent(LocationType.Street, City);            // city -> street, no neighborhood
        Location.EnsureValidParent(LocationType.Neighborhood, Damascus);  // governorate -> neighborhood
    }

    [Theory]
    [InlineData(LocationType.Governorate)]
    [InlineData(LocationType.City)]
    public void EnsureValidParent_RejectsSameOrHigherLevel(LocationType type) =>
        Assert.Throws<DomainException>(() => Location.EnsureValidParent(type, City));

    [Fact]
    public void EnsureValidParent_CountryHasNoParent_EverythingElseNeedsOne()
    {
        Location.EnsureValidParent(LocationType.Country, null);
        Assert.Throws<DomainException>(() => Location.EnsureValidParent(LocationType.Country, Damascus));
        Assert.Throws<DomainException>(() => Location.EnsureValidParent(LocationType.Governorate, null));
    }

    [Fact]
    public void SetPath_BuildsTheIdPathFromTheParent()
    {
        Damascus.Path = "/1/2/";
        Damascus.Depth = 1;
        var child = Place(30, LocationType.City, "حمص", "Homs", 2);

        child.SetPath(Damascus);

        Assert.Equal("/1/2/30/", child.Path);
        Assert.Equal(2, child.Depth);
    }
}
