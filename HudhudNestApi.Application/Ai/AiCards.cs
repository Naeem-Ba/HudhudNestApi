using System.Globalization;
using HudhudNestApi.Application.Listings.DTOs;

namespace HudhudNestApi.Application.Ai;

/// <summary>
/// Builds listing cards and comparison tables from the public listing record. Contact details, owner identity and
/// exact hidden coordinates are never part of a card. Numbers are written invariantly; the client formats them
/// in the interface language.
/// </summary>
public static class AiCards
{
    public static AiPropertyCard ToCard(PropertyDto p, string? preferredListingType = null)
    {
        var (price, kind) = PriceOf(p, preferredListingType);
        return new AiPropertyCard(
            p.Id,
            p.Title,
            p.ListingType,
            price,
            kind,
            p.CurrencyCode,
            p.Rooms,
            p.Area,
            p.AreaUnit,
            p.Floor,
            PlaceOf(p),
            p.MainImageUrl ?? p.ImageUrls.FirstOrDefault(),
            p.IsFeatured,
            string.IsNullOrWhiteSpace(p.AgencyName) ? null : new AiAgencyBadge(p.AgencyName!, p.AgencySlug, p.AgencyIsVerified == true));
    }

    public static (decimal? Price, string? Kind) PriceOf(PropertyDto p, string? preferredListingType)
    {
        var rent = p.ColdRent ?? p.WarmRent;
        var rentKind = p.ColdRent is not null ? "ColdRent" : p.WarmRent is not null ? "WarmRent" : null;

        return p.ListingType switch
        {
            "ForSale" => (p.PurchasePrice, p.PurchasePrice is null ? null : "Purchase"),
            "ForRent" => (rent, rentKind),
            _ when preferredListingType == "ForRent" && rent is not null => (rent, rentKind),
            _ when p.PurchasePrice is not null => (p.PurchasePrice, "Purchase"),
            _ => (rent, rentKind)
        };
    }

    private static string? PlaceOf(PropertyDto p)
    {
        var parts = new[] { p.NeighborhoodText, p.DistrictText, p.City }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .ToList();
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>
    /// Side-by-side values. A row is marked not comparable when the listings use different currencies or area
    /// units: the table then shows each value as written instead of implying an order (the area unit is not
    /// converted by the listing search either).
    /// </summary>
    public static AiComparison Compare(IReadOnlyList<PropertyDto> listings)
    {
        var cards = listings.Select(l => ToCard(l)).ToList();
        var rows = new List<AiComparisonRow>();

        var sameCurrency = cards.Select(c => c.CurrencyCode).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        var sameUnit = cards.Select(c => c.AreaUnit).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;

        rows.Add(new AiComparisonRow("listingType", cards.Select(c => (string?)c.ListingType).ToList(), true, null));
        rows.Add(new AiComparisonRow("price",
            cards.Select(c => c.Price is null ? null : $"{Invariant(c.Price)} {c.CurrencyCode}").ToList(),
            sameCurrency, sameCurrency ? null : "CURRENCY_DIFFERS"));
        rows.Add(new AiComparisonRow("priceKind", cards.Select(c => c.PriceKind).ToList(), true, null));
        rows.Add(new AiComparisonRow("area",
            cards.Select(c => c.Area is null ? null : $"{Invariant(c.Area)} {c.AreaUnit}").ToList(),
            sameUnit, sameUnit ? null : "UNITS_DIFFER"));

        var perSquareMetre = sameCurrency && cards.All(c => c.AreaUnit == "SquareMeter")
            ? cards.Select(c => c.Price is { } price && c.Area is > 0 ? Invariant(decimal.Round(price / c.Area!.Value, 0)) : null).ToList()
            : cards.Select(_ => (string?)null).ToList();
        rows.Add(new AiComparisonRow("pricePerSquareMeter", perSquareMetre, perSquareMetre.Any(v => v is not null), perSquareMetre.Any(v => v is not null) ? null : "NOT_COMPUTABLE"));

        rows.Add(new AiComparisonRow("rooms", cards.Select(c => c.Rooms?.ToString(CultureInfo.InvariantCulture)).ToList(), true, null));
        rows.Add(new AiComparisonRow("floor", cards.Select(c => c.Floor?.ToString(CultureInfo.InvariantCulture)).ToList(), true, null));
        rows.Add(new AiComparisonRow("place", cards.Select(c => c.PlaceLabel).ToList(), true, null));
        rows.Add(new AiComparisonRow("hasElevator", listings.Select(l => Bool(l.HasElevator)).ToList(), true, null));
        rows.Add(new AiComparisonRow("hasBalcony", listings.Select(l => Bool(l.HasBalcony)).ToList(), true, null));
        rows.Add(new AiComparisonRow("hasParkingSpace", listings.Select(l => Bool(l.HasParkingSpace)).ToList(), true, null));
        rows.Add(new AiComparisonRow("furnishingStatus", listings.Select(l => Text(l.FurnishingStatus)).ToList(), true, null));
        rows.Add(new AiComparisonRow("heatingType", listings.Select(l => Text(l.HeatingType)).ToList(), true, null));
        rows.Add(new AiComparisonRow("legalStatus", listings.Select(l => Text(l.LegalStatus)).ToList(), true, null));
        rows.Add(new AiComparisonRow("agency", cards.Select(c => c.Agency?.Name).ToList(), true, null));

        return new AiComparison(cards, rows);
    }

    private static string Invariant(decimal? value) => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string? Bool(bool value) => value ? "true" : "false";

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) || value == "Unknown" ? null : value;
}
