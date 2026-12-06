using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Tests.Marketing.HomeCards;

internal static class Cand
{
    public static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    public static readonly HomeCardsOptions Options = new();

    public static HomeCandidate Make(
        string listingType = "ForSale", int? type = 1, int? gov = 1, int? district = null, int? neighborhood = null,
        decimal? sale = 100_000, decimal? rent = null, string currency = "USD", int? rooms = 3, decimal? area = 100, int? floor = 2,
        bool featured = false, double? km = null, Guid? id = null, int ageDays = 1)
        => new(id ?? Guid.NewGuid(), "t", listingType, type, gov, district, neighborhood, rent, null, sale, currency, rooms, area, floor,
            featured, Now.AddDays(-ageDays), null, km is null ? null : km * 1000);

    public static HomeInterest Interest(HomeArea? area = null, HomeCriteria? criteria = null, HomeInterestSource source = HomeInterestSource.CurrentSearch)
        => new(source, area ?? HomeArea.None, criteria ?? HomeCriteria.None);
}

public sealed class HomeCardMatchingTests
{
    private static readonly HomeCardsOptions O = Cand.Options;

    // ── tiers: the order of expansion ──────────────────────────────────────────────

    [Fact]
    public void Tier_follows_the_expansion_order_neighborhood_district_rings_governorate_other()
    {
        var area = new HomeArea(GovernorateId: 1, DistrictId: 10, NeighborhoodId: 100, Latitude: null, Longitude: null);
        var i = Cand.Interest(area);

        Assert.Equal(HomeTier.SameNeighborhood, HomeCardMatching.TierOf(Cand.Make(neighborhood: 100, district: 10), i, O));
        Assert.Equal(HomeTier.SameDistrict, HomeCardMatching.TierOf(Cand.Make(district: 10, neighborhood: 101), i, O));
        Assert.Equal(HomeTier.Ring1, HomeCardMatching.TierOf(Cand.Make(district: 11, km: 1.5), i, O));
        Assert.Equal(HomeTier.Ring2, HomeCardMatching.TierOf(Cand.Make(district: 11, km: 4), i, O));
        Assert.Equal(HomeTier.Ring3, HomeCardMatching.TierOf(Cand.Make(district: 11, km: 9), i, O));
        Assert.Equal(HomeTier.Ring4, HomeCardMatching.TierOf(Cand.Make(district: 11, km: 19), i, O));
        Assert.Equal(HomeTier.SameGovernorate, HomeCardMatching.TierOf(Cand.Make(district: 11, km: 80), i, O));
        Assert.Equal(HomeTier.OtherGovernorate, HomeCardMatching.TierOf(Cand.Make(gov: 2, km: 80), i, O));
    }

    [Fact]
    public void Tier_is_general_when_no_area_is_known()
        => Assert.Equal(HomeTier.General, HomeCardMatching.TierOf(Cand.Make(), Cand.Interest(), O));

    [Fact]
    public void Geo_scores_fall_as_the_tier_widens()
    {
        var scores = Enum.GetValues<HomeTier>().Where(t => t != HomeTier.General).Select(t => HomeCardMatching.GeoScoreOf(t, O)).ToArray();
        for (var i = 1; i < scores.Length; i++)
            Assert.True(scores[i] < scores[i - 1], $"tier {i} should score below tier {i - 1}");
        Assert.Equal(1d, scores[0]);
    }

    [Fact]
    public void Geo_score_stays_valid_when_fewer_rings_are_configured()
    {
        var two = new HomeCardsOptions { RingsKm = [2, 5], TierGeoScores = [1, .9, .8, .6, .4, .2] };
        Assert.Equal(.4, HomeCardMatching.GeoScoreOf(HomeTier.SameGovernorate, two));
        Assert.Equal(.2, HomeCardMatching.GeoScoreOf(HomeTier.OtherGovernorate, two));
        Assert.Equal(.8, HomeCardMatching.GeoScoreOf(HomeTier.Ring1, two));
    }

    // ── spec score ─────────────────────────────────────────────────────────────────

    [Fact]
    public void No_specification_scores_one()
        => Assert.Equal(1d, HomeCardMatching.SpecScoreOf(Cand.Make(), HomeCriteria.None, O, CurrencyRates.Empty));

    [Fact]
    public void Only_given_specifications_count()
    {
        // The visitor gave only a rooms range: a different property type must not pull the score down.
        var want = new HomeCriteria(MinRooms: 3, MaxRooms: 3);
        Assert.Equal(1d, HomeCardMatching.SpecScoreOf(Cand.Make(type: 99, rooms: 3), want, O, CurrencyRates.Empty));
    }

    [Fact]
    public void A_missing_value_earns_the_neutral_score_not_an_exclusion()
    {
        var want = new HomeCriteria(MinRooms: 3, MaxRooms: 3);
        var score = HomeCardMatching.SpecScoreOf(Cand.Make(rooms: null), want, O, CurrencyRates.Empty);
        Assert.Equal(O.MissingValueScore, score);
    }

    [Fact]
    public void Price_outside_the_range_falls_linearly_and_inside_is_perfect()
    {
        var want = new HomeCriteria(MaxPrice: 100_000m);
        Assert.Equal(1d, HomeCardMatching.SpecScoreOf(Cand.Make(sale: 90_000), want, O, CurrencyRates.Empty));
        var over = HomeCardMatching.SpecScoreOf(Cand.Make(sale: 115_000), want, O, CurrencyRates.Empty);
        Assert.InRange(over, 0.4, 0.6);
        Assert.Equal(0d, HomeCardMatching.SpecScoreOf(Cand.Make(sale: 200_000), want, O, CurrencyRates.Empty));
    }

    [Fact]
    public void Price_in_another_currency_is_converted_and_unknown_currency_is_neutral()
    {
        var rates = new CurrencyRates(new Dictionary<string, decimal> { ["USD"] = 1m, ["SYP"] = 10_000m });
        var want = new HomeCriteria(MaxPrice: 100_000m, CurrencyCode: "USD");
        // 500,000,000 SYP = 50,000 USD: inside the range.
        Assert.Equal(1d, HomeCardMatching.SpecScoreOf(Cand.Make(sale: 500_000_000, currency: "SYP"), want, O, rates));
        // A currency with no rate cannot be judged: neutral, never a false match.
        Assert.Equal(O.MissingValueScore, HomeCardMatching.SpecScoreOf(Cand.Make(sale: 5, currency: "XXX"), want, O, rates));
    }

    [Fact]
    public void Rent_wish_reads_the_rent_and_sale_wish_reads_the_sale_price()
    {
        var rentListing = Cand.Make(listingType: "ForRent", sale: null, rent: 300);
        var want = new HomeCriteria(ListingType.ForRent, MaxPrice: 400m);
        Assert.Equal(1d, HomeCardMatching.SpecScoreOf(rentListing, want, O, CurrencyRates.Empty));
    }

    [Fact]
    public void A_listing_for_rent_and_sale_answers_both_wishes()
    {
        var both = Cand.Make(listingType: "ForRentAndSale");
        Assert.False(HomeCardMatching.PrimaryMismatch(both, new HomeCriteria(ListingType.ForRent)));
        Assert.False(HomeCardMatching.PrimaryMismatch(both, new HomeCriteria(ListingType.ForSale)));
    }

    // ── primary mismatch and gates ─────────────────────────────────────────────────

    [Fact]
    public void A_rental_is_never_offered_to_a_buyer_and_a_wrong_type_is_never_offered()
    {
        Assert.True(HomeCardMatching.PrimaryMismatch(Cand.Make(listingType: "ForRent"), new HomeCriteria(ListingType.ForSale)));
        Assert.True(HomeCardMatching.PrimaryMismatch(Cand.Make(type: 2), new HomeCriteria(PropertyTypeId: 1)));
        Assert.False(HomeCardMatching.PrimaryMismatch(Cand.Make(type: null), new HomeCriteria(PropertyTypeId: 1)));
    }

    [Fact]
    public void Select_never_returns_a_primary_mismatch_even_when_nothing_else_exists()
    {
        var wrong = Cand.Make(listingType: "ForRent", featured: true);
        var chosen = HomeCardMatching.Select([wrong], Cand.Interest(new HomeArea(GovernorateId: 1), new HomeCriteria(ListingType.ForSale)), O, CurrencyRates.Empty, Cand.Now);
        Assert.Empty(chosen);
    }

    [Fact]
    public void Other_governorate_needs_two_specs_and_a_near_perfect_fit()
    {
        var area = new HomeArea(GovernorateId: 1);
        var one = Cand.Interest(area, new HomeCriteria(ListingType.ForSale));
        var two = Cand.Interest(area, new HomeCriteria(ListingType.ForSale, PropertyTypeId: 1));

        Assert.False(HomeCardMatching.Passes(HomeTier.OtherGovernorate, 1d, one, O));
        Assert.True(HomeCardMatching.Passes(HomeTier.OtherGovernorate, 0.95, two, O));
        Assert.False(HomeCardMatching.Passes(HomeTier.OtherGovernorate, 0.8, two, O));
        Assert.False(HomeCardMatching.Passes(HomeTier.SameGovernorate, 0.4, two, O));
        Assert.True(HomeCardMatching.Passes(HomeTier.SameGovernorate, 0.6, two, O));
    }

    [Fact]
    public void Other_governorate_can_be_switched_off()
    {
        var off = new HomeCardsOptions { AllowOtherGovernorates = false };
        var two = Cand.Interest(new HomeArea(GovernorateId: 1), new HomeCriteria(ListingType.ForSale, PropertyTypeId: 1));
        Assert.False(HomeCardMatching.Passes(HomeTier.OtherGovernorate, 1d, two, off));
    }

    // ── featured ───────────────────────────────────────────────────────────────────

    [Fact]
    public void A_featured_listing_in_another_governorate_earns_no_featured_bonus()
    {
        var i = Cand.Interest(new HomeArea(GovernorateId: 1), new HomeCriteria(ListingType.ForSale, PropertyTypeId: 1));
        var far = HomeCardMatching.Score(Cand.Make(gov: 2, featured: true), i, O, CurrencyRates.Empty, Cand.Now);
        Assert.False(far.CountsAsFeatured);
        var near = HomeCardMatching.Score(Cand.Make(gov: 1, featured: true), i, O, CurrencyRates.Empty, Cand.Now);
        Assert.True(near.CountsAsFeatured);
        Assert.True(near.FinalScore > HomeCardMatching.Score(Cand.Make(gov: 1), i, O, CurrencyRates.Empty, Cand.Now).FinalScore);
    }

    [Fact]
    public void A_featured_listing_that_fails_the_quality_gate_is_not_shown_at_all()
    {
        var i = Cand.Interest(new HomeArea(GovernorateId: 1), new HomeCriteria(MinRooms: 5, MaxRooms: 6));
        var bad = Cand.Make(rooms: 1, featured: true); // spec score 0
        Assert.Empty(HomeCardMatching.Select([bad], i, O, CurrencyRates.Empty, Cand.Now));
    }

    [Fact]
    public void Featured_listings_that_passed_come_first_and_are_capped()
    {
        var i = Cand.Interest(new HomeArea(GovernorateId: 1));
        var featured = Enumerable.Range(0, 6).Select(_ => Cand.Make(featured: true, ageDays: 20)).ToList();
        var ordinary = Enumerable.Range(0, 6).Select(_ => Cand.Make(ageDays: 0)).ToList();
        var chosen = HomeCardMatching.Select(ordinary.Concat(featured), i, O, CurrencyRates.Empty, Cand.Now);

        Assert.Equal(O.TargetPropertyCards, chosen.Count);
        Assert.True(chosen.Take(O.MaxFeaturedCards).All(c => c.CountsAsFeatured));
        Assert.Equal(O.MaxFeaturedCards, chosen.Count(c => c.CountsAsFeatured));
    }

    // ── expansion by count ─────────────────────────────────────────────────────────

    [Fact]
    public void A_wider_circle_is_not_opened_while_the_smaller_one_has_enough()
    {
        var i = Cand.Interest(new HomeArea(GovernorateId: 1, DistrictId: 10, NeighborhoodId: 100));
        var inside = Enumerable.Range(0, 6).Select(_ => Cand.Make(district: 10, neighborhood: 100)).ToList();
        var outside = Enumerable.Range(0, 6).Select(_ => Cand.Make(district: 11, km: 3)).ToList();

        var chosen = HomeCardMatching.Select(outside.Concat(inside), i, O, CurrencyRates.Empty, Cand.Now);

        Assert.All(chosen, c => Assert.Equal(HomeTier.SameNeighborhood, c.Tier));
    }

    [Fact]
    public void The_search_widens_step_by_step_when_the_small_circle_is_empty()
    {
        var i = Cand.Interest(new HomeArea(GovernorateId: 1, DistrictId: 10, NeighborhoodId: 100));
        var two = new[] { Cand.Make(district: 10, neighborhood: 100), Cand.Make(district: 10, neighborhood: 100) };
        var ring = Enumerable.Range(0, 3).Select(_ => Cand.Make(district: 11, km: 6)).ToArray();
        var gov = Enumerable.Range(0, 5).Select(_ => Cand.Make(district: 12, km: 70)).ToArray();

        var chosen = HomeCardMatching.Select(gov.Concat(ring).Concat(two), i, O, CurrencyRates.Empty, Cand.Now);

        Assert.Equal(O.TargetPropertyCards, chosen.Count);
        Assert.Equal(2, chosen.Count(c => c.Tier == HomeTier.SameNeighborhood));
        Assert.Equal(3, chosen.Count(c => c.Tier == HomeTier.Ring3));
        Assert.Equal(1, chosen.Count(c => c.Tier == HomeTier.SameGovernorate));
    }

    [Fact]
    public void Each_listing_appears_once()
    {
        var id = Guid.NewGuid();
        var chosen = HomeCardMatching.Select([Cand.Make(id: id), Cand.Make(id: id)], Cand.Interest(new HomeArea(GovernorateId: 1)), O, CurrencyRates.Empty, Cand.Now);
        Assert.Single(chosen);
    }

    [Fact]
    public void Within_a_tier_the_better_match_wins()
    {
        var i = Cand.Interest(new HomeArea(GovernorateId: 1, DistrictId: 10), new HomeCriteria(MinRooms: 3, MaxRooms: 3));
        var perfect = Cand.Make(district: 10, rooms: 3);
        var fair = Cand.Make(district: 10, rooms: 2);
        var chosen = HomeCardMatching.Select([fair, perfect], i, O, CurrencyRates.Empty, Cand.Now);
        Assert.Equal(perfect.Id, chosen[0].Candidate.Id);
    }

    [Fact]
    public void General_interest_returns_the_newest_when_nothing_is_known()
    {
        var old = Cand.Make(ageDays: 25);
        var fresh = Cand.Make(ageDays: 0);
        var chosen = HomeCardMatching.Select([old, fresh], Cand.Interest(source: HomeInterestSource.None), O, CurrencyRates.Empty, Cand.Now);
        Assert.Equal(fresh.Id, chosen[0].Candidate.Id);
    }

    [Fact]
    public void Tier_names_are_stable_api_values()
    {
        Assert.Equal("same_neighborhood", HomeCardMatching.TierName(HomeTier.SameNeighborhood));
        Assert.Equal("nearby", HomeCardMatching.TierName(HomeTier.Ring3));
        Assert.Equal("general", HomeCardMatching.TierName(HomeTier.General));
    }
}

/// <summary>The weights in docs/HOME-CARDS.md are product decisions: changing one must be deliberate, so the defaults are pinned.</summary>
public sealed class HomeCardOptionsDefaultsTests
{
    [Fact]
    public void Defaults_match_the_documented_values()
    {
        var o = new HomeCardsOptions();
        Assert.Equal([0.55, 0.30, 0.12, 0.03], [o.MatchWeight, o.GeoWeight, o.FeaturedWeight, o.RecencyWeight]);
        Assert.Equal(1.0, o.MatchWeight + o.GeoWeight + o.FeaturedWeight + o.RecencyWeight, 10);
        Assert.Equal([2d, 5d, 10d, 20d], o.RingsKm);
        Assert.Equal([1.0, 0.95, 0.9, 0.8, 0.65, 0.5, 0.35, 0.15], o.TierGeoScores);
        Assert.Equal([30d, 25d, 20d, 10d, 8d, 4d], [o.ListingTypeWeight, o.PropertyTypeWeight, o.PriceWeight, o.RoomsWeight, o.AreaWeight, o.FloorWeight]);
        Assert.Equal(0.55, o.MinSpecScore);
        Assert.Equal(0.90, o.MinSpecScoreOtherGovernorate);
        Assert.Equal((6, 4, 3, 90, 3, 7, 60, 120), (o.TargetPropertyCards, o.MaxFeaturedCards, o.MaxPromoCards, o.PinnedPriority, o.PromoEvery, o.RotationSeconds, o.CacheSeconds, o.CandidateLimit));
    }

    [Fact]
    public void Tier_geo_scores_have_one_value_per_tier()
        => Assert.Equal(Enum.GetValues<HomeTier>().Count(t => t != HomeTier.General), new HomeCardsOptions().TierGeoScores.Length);
}
