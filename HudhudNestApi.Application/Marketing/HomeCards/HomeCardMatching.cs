using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Marketing.HomeCards;

/// <summary>How close a listing is to the visitor's area, smallest first. The order IS the expansion order.</summary>
public enum HomeTier
{
    SameNeighborhood = 0,
    SameDistrict = 1,
    Ring1 = 2,
    Ring2 = 3,
    Ring3 = 4,
    Ring4 = 5,
    SameGovernorate = 6,
    OtherGovernorate = 7,
    /// <summary>No area is known: nothing is "near", every listing is general.</summary>
    General = 8
}

/// <summary>One on-market listing the database returned for scoring (public data only, no coordinates).</summary>
public sealed record HomeCandidate(
    Guid Id,
    string Title,
    string ListingType,
    int? PropertyTypeId,
    int? GovernorateId,
    int? DistrictId,
    int? NeighborhoodId,
    decimal? ColdRent,
    decimal? WarmRent,
    decimal? PurchasePrice,
    string CurrencyCode,
    int? Rooms,
    decimal? Area,
    int? Floor,
    bool IsFeatured,
    DateTime ActivityAtUtc,
    string? MainImageUrl,
    /// <summary>Straight-line distance to the area's centre; null when no centre is known.</summary>
    double? DistanceMeters);

public sealed record ScoredCandidate(
    HomeCandidate Candidate,
    HomeTier Tier,
    double SpecScore,
    double GeoScore,
    double FinalScore,
    bool CountsAsFeatured);

/// <summary>
/// The matching engine, as pure functions: no database, no clock of its own, so every rule can be tested exactly.
/// Order of work: (1) place every candidate in a tier from its distance and administrative relation to the visitor's
/// area; (2) score it against the visitor's specifications; (3) walk the tiers from the smallest and stop widening as
/// soon as enough suitable listings were found; (4) put featured listings that passed the same gates first.
/// </summary>
public static class HomeCardMatching
{
    public static HomeTier TierOf(HomeCandidate c, HomeInterest interest, HomeCardsOptions options)
    {
        var area = interest.Area;
        if (!area.IsKnown)
            return HomeTier.General;

        if (area.NeighborhoodId is { } nb && c.NeighborhoodId == nb)
            return HomeTier.SameNeighborhood;
        if (area.DistrictId is { } d && c.DistrictId == d)
            return HomeTier.SameDistrict;

        if (c.DistanceMeters is { } meters)
        {
            var km = meters / 1000d;
            var rings = options.RingsKm;
            for (var i = 0; i < rings.Length && i < 4; i++)
            {
                if (km <= rings[i])
                    return HomeTier.Ring1 + i;
            }
        }

        if (area.GovernorateId is { } g)
            return c.GovernorateId == g ? HomeTier.SameGovernorate : HomeTier.OtherGovernorate;

        // A point without an administrative area (the device position): beyond the last circle is "far".
        return HomeTier.OtherGovernorate;
    }

    public static double GeoScoreOf(HomeTier tier, HomeCardsOptions options)
    {
        if (tier == HomeTier.General)
            return 0.5;

        var scores = options.TierGeoScores;
        if (scores.Length == 0)
            return 0.5;

        // The configured list is in this order: neighbourhood, district, rings, governorate, other. Rings the
        // configuration does not have are skipped (fewer rings = a shorter list), so the index is computed from
        // the number of rings actually configured.
        var ringCount = Math.Min(4, options.RingsKm.Length);
        var index = tier switch
        {
            HomeTier.SameNeighborhood => 0,
            HomeTier.SameDistrict => 1,
            HomeTier.SameGovernorate => 2 + ringCount,
            HomeTier.OtherGovernorate => 3 + ringCount,
            _ => 2 + (tier - HomeTier.Ring1)
        };
        return scores[Math.Min(index, scores.Length - 1)];
    }

    /// <summary>
    /// 0-1: the weighted average of how well the listing fits each specification the visitor GAVE. A specification not
    /// given is not part of the average; a listing that has no value for one that was given earns
    /// <see cref="HomeCardsOptions.MissingValueScore"/> for it (never an automatic exclusion). No specification at all = 1.
    /// </summary>
    public static double SpecScoreOf(HomeCandidate c, HomeCriteria want, HomeCardsOptions o, CurrencyRates rates)
    {
        if (want.IsEmpty)
            return 1d;

        double total = 0, weight = 0;
        void Add(double w, double fit) { total += w * fit; weight += w; }

        if (want.ListingType is { } wanted)
            Add(o.ListingTypeWeight, ListingTypeFit(c.ListingType, wanted));

        if (want.PropertyTypeId is { } type)
            Add(o.PropertyTypeWeight, c.PropertyTypeId is null ? o.MissingValueScore : c.PropertyTypeId == type ? 1d : 0d);

        if (want.HasPrice)
            Add(o.PriceWeight, PriceFit(c, want, o, rates));

        if (want.HasRooms)
            Add(o.RoomsWeight, c.Rooms is null ? o.MissingValueScore : RangeFit(c.Rooms.Value, want.MinRooms, want.MaxRooms, Math.Max(1, want.MinRooms ?? 1) * 0.5));

        if (want.HasArea)
            Add(o.AreaWeight, c.Area is null ? o.MissingValueScore : RangeFit((double)c.Area.Value, (double?)want.MinArea, (double?)want.MaxArea, 0.25 * (double)(want.MinArea ?? want.MaxArea ?? 40m)));

        if (want.HasFloor)
            Add(o.FloorWeight, c.Floor is null ? o.MissingValueScore : RangeFit(c.Floor.Value, want.FloorFrom, want.FloorTo, 1.5));

        return weight <= 0 ? 1d : Math.Clamp(total / weight, 0d, 1d);
    }

    private static double ListingTypeFit(string listingType, ListingType wanted)
    {
        if (string.Equals(listingType, wanted.ToString(), StringComparison.OrdinalIgnoreCase))
            return 1d;
        // A listing offered for rent AND sale answers either wish.
        return string.Equals(listingType, nameof(ListingType.ForRentAndSale), StringComparison.OrdinalIgnoreCase) ? 0.9 : 0d;
    }

    /// <summary>1 inside [min,max]; falling linearly to 0 across <paramref name="slack"/> units outside.</summary>
    private static double RangeFit(double value, double? min, double? max, double slack)
    {
        slack = Math.Max(slack, 0.0001);
        if (min is { } lo && value < lo)
            return Math.Max(0d, 1d - (lo - value) / slack);
        if (max is { } hi && value > hi)
            return Math.Max(0d, 1d - (value - hi) / slack);
        return 1d;
    }

    private static double PriceFit(HomeCandidate c, HomeCriteria want, HomeCardsOptions o, CurrencyRates rates)
    {
        // The price the visitor's wish is about: the sale price for a sale wish, the rent for a rent wish; when the
        // wish says neither, whichever price the listing has.
        decimal? price = want.ListingType switch
        {
            ListingType.ForSale => c.PurchasePrice,
            ListingType.ForRent => c.ColdRent ?? c.WarmRent,
            _ => c.PurchasePrice ?? c.ColdRent ?? c.WarmRent
        };
        if (price is null)
            return o.MissingValueScore;

        // Read in the visitor's currency when both have a rate; otherwise a different currency cannot be judged and
        // earns the neutral score (never a false match, never an exclusion).
        if (!string.IsNullOrWhiteSpace(want.CurrencyCode) && !string.Equals(want.CurrencyCode, c.CurrencyCode, StringComparison.OrdinalIgnoreCase))
        {
            var converted = rates.Convert(price.Value, c.CurrencyCode, want.CurrencyCode!);
            if (converted is null)
                return o.MissingValueScore;
            price = converted;
        }

        var reference = (double)(want.MaxPrice ?? want.MinPrice ?? price.Value);
        return RangeFit((double)price.Value, (double?)want.MinPrice, (double?)want.MaxPrice, Math.Max(reference * o.PriceTolerance, 0.0001));
    }

    /// <summary>Scores one candidate. <see cref="ScoredCandidate.CountsAsFeatured"/> is true only for a featured listing that also passes every gate for its tier.</summary>
    public static ScoredCandidate Score(HomeCandidate c, HomeInterest interest, HomeCardsOptions o, CurrencyRates rates, DateTime nowUtc)
    {
        var tier = TierOf(c, interest, o);
        var spec = SpecScoreOf(c, interest.Criteria, o, rates);
        var geo = GeoScoreOf(tier, o);

        var passes = Passes(tier, spec, interest, o);
        // A featured listing in another governorate earns no featured bonus: it is only shown as an ordinary strong match.
        var featured = c.IsFeatured && passes && tier != HomeTier.OtherGovernorate;

        var recency = o.RecencyDays <= 0 ? 0d : Math.Clamp(1d - (nowUtc - c.ActivityAtUtc).TotalDays / o.RecencyDays, 0d, 1d);
        var sum = o.MatchWeight + o.GeoWeight + o.FeaturedWeight + o.RecencyWeight;
        var final = sum <= 0 ? 0d
            : (o.MatchWeight * spec + o.GeoWeight * geo + (featured ? o.FeaturedWeight : 0d) + o.RecencyWeight * recency) / sum;

        return new ScoredCandidate(c, tier, spec, geo, final, featured);
    }

    /// <summary>
    /// What the visitor wants at the most basic level: a rental is never offered to someone who asked to buy, and a type
    /// the listing definitely is not (villa vs shop) is never offered. A listing with no type recorded is not a mismatch.
    /// </summary>
    public static bool PrimaryMismatch(HomeCandidate c, HomeCriteria want)
    {
        if (want.ListingType is { } wanted && ListingTypeFit(c.ListingType, wanted) <= 0d)
            return true;
        return want.PropertyTypeId is { } type && c.PropertyTypeId is { } actual && actual != type;
    }

    /// <summary>The quality gate: a listing that fails it is never shown, whatever it paid for.</summary>
    public static bool Passes(HomeTier tier, double spec, HomeInterest interest, HomeCardsOptions o)
    {
        if (spec < o.MinSpecScore)
            return false;

        if (tier == HomeTier.OtherGovernorate)
            return o.AllowOtherGovernorates && interest.Criteria.Count >= 2 && spec >= o.MinSpecScoreOtherGovernorate;

        return true;
    }

    /// <summary>
    /// Picks the property cards. Tiers are opened one at a time, smallest first, and the walk stops as soon as the
    /// target number of suitable listings is reached: a listing in a smaller circle is never skipped for a farther one,
    /// and a farther circle is never opened just because it holds more. Featured listings that passed the gates come first
    /// (at most <see cref="HomeCardsOptions.MaxFeaturedCards"/>), then the best-matching ordinary ones. Each listing appears once.
    /// </summary>
    public static IReadOnlyList<ScoredCandidate> Select(
        IEnumerable<HomeCandidate> candidates, HomeInterest interest, HomeCardsOptions o, CurrencyRates rates, DateTime nowUtc)
    {
        var scored = candidates
            .GroupBy(c => c.Id).Select(g => g.First())
            .Select(c => Score(c, interest, o, rates, nowUtc))
            .Where(s => !PrimaryMismatch(s.Candidate, interest.Criteria) && Passes(s.Tier, s.SpecScore, interest, o))
            .ToList();

        var chosen = new List<ScoredCandidate>();
        foreach (var tier in scored.Select(s => s.Tier).Distinct().OrderBy(t => t))
        {
            chosen.AddRange(scored.Where(s => s.Tier == tier).OrderByDescending(s => s.FinalScore).ThenByDescending(s => s.Candidate.ActivityAtUtc));
            if (chosen.Count >= o.TargetPropertyCards)
                break;
        }

        var featured = chosen.Where(s => s.CountsAsFeatured).OrderByDescending(s => s.FinalScore).Take(Math.Max(0, o.MaxFeaturedCards)).ToList();
        // A featured listing beyond the cap is still a good match, so it may appear, but as an ordinary card (no featured label).
        var ordinary = chosen.Where(s => !featured.Contains(s)).OrderByDescending(s => s.FinalScore)
            .Select(s => s.CountsAsFeatured ? s with { CountsAsFeatured = false } : s);

        return featured.Concat(ordinary).Take(Math.Max(1, o.TargetPropertyCards)).ToList();
    }

    public static string TierName(HomeTier tier) => tier switch
    {
        HomeTier.SameNeighborhood => "same_neighborhood",
        HomeTier.SameDistrict => "same_district",
        HomeTier.Ring1 or HomeTier.Ring2 or HomeTier.Ring3 or HomeTier.Ring4 => "nearby",
        HomeTier.SameGovernorate => "same_governorate",
        HomeTier.OtherGovernorate => "other_governorate",
        _ => "general"
    };
}
