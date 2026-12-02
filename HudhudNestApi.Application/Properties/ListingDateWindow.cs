using System.Linq.Expressions;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Properties;

/// <summary>The date filter parameters shared by the list search and the nearby (PostGIS) search.</summary>
public interface IListingDateFilter
{
    /// <summary>all (or empty), 24h, 7d, 30d, 90d or custom.</summary>
    string? DatePreset { get; }

    /// <summary>custom only: start of the window, inclusive, an instant (UTC).</summary>
    DateTime? DateFrom { get; }

    /// <summary>custom only: end of the window, EXCLUSIVE, an instant (UTC). The client sends the start of the day after the last chosen day.</summary>
    DateTime? DateTo { get; }

    /// <summary>published (original publication date) or activity (last renewal, else publication). Default activity.</summary>
    string? DateBasis { get; }
}

/// <summary>
/// One definition of the listing date filter, so the EF search, the raw-SQL nearby search and the validator agree
/// (listing dates, 2026-12-02). Which date is compared is the user's choice and is always named in the UI:
/// <c>published</c> = the original publication, <c>activity</c> = the last renewal, else the original publication.
/// A listing with no publication date (old data) falls back to its creation date for these comparisons only; nothing is written.
/// </summary>
public static class ListingDateWindow
{
    public const string Published = "published";
    public const string Activity = "activity";
    public const string Custom = "custom";

    /// <summary>Longest custom window; a wider one is the same as no date filter for any practical search.</summary>
    public static readonly TimeSpan MaxCustomSpan = TimeSpan.FromDays(366);

    private static readonly Dictionary<string, TimeSpan> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["24h"] = TimeSpan.FromHours(24),
        ["7d"] = TimeSpan.FromDays(7),
        ["30d"] = TimeSpan.FromDays(30),
        ["90d"] = TimeSpan.FromDays(90)
    };

    public static readonly Expression<Func<Property, DateTime>> PublishedKey = p => p.PublishedAt ?? p.CreatedAt;
    public static readonly Expression<Func<Property, DateTime>> ActivityKey = p => p.RenewedAt ?? p.PublishedAt ?? p.CreatedAt;

    public static bool IsAll(string? preset)
        => string.IsNullOrWhiteSpace(preset) || preset.Trim().Equals("all", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeBasis(string? basis)
        => string.Equals(basis?.Trim(), Published, StringComparison.OrdinalIgnoreCase) ? Published : Activity;

    public static Expression<Func<Property, DateTime>> KeyFor(string? basis)
        => NormalizeBasis(basis) == Published ? PublishedKey : ActivityKey;

    public static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        DateTimeKind.Utc => value,
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    /// <summary>The resolved window: <c>From</c> inclusive, <c>ToExclusive</c> exclusive, either may be null (open). Null means no date filter.</summary>
    public static (DateTime? From, DateTime? ToExclusive)? Resolve(IListingDateFilter filter, DateTime nowUtc)
    {
        if (IsAll(filter.DatePreset))
            return null;

        var preset = filter.DatePreset!.Trim();
        if (Presets.TryGetValue(preset, out var span))
            return (nowUtc - span, null);

        if (preset.Equals(Custom, StringComparison.OrdinalIgnoreCase) && (filter.DateFrom.HasValue || filter.DateTo.HasValue))
            return (filter.DateFrom is { } f ? ToUtc(f) : null, filter.DateTo is { } t ? ToUtc(t) : null);

        return null;
    }

    /// <summary>The first problem with the date parameters, or null when they are acceptable.</summary>
    public static string? Validate(IListingDateFilter filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.DateBasis) &&
            !filter.DateBasis.Trim().Equals(Published, StringComparison.OrdinalIgnoreCase) &&
            !filter.DateBasis.Trim().Equals(Activity, StringComparison.OrdinalIgnoreCase))
            return "DateBasis must be 'published' or 'activity'.";

        var isCustom = filter.DatePreset?.Trim().Equals(Custom, StringComparison.OrdinalIgnoreCase) == true;
        if (!IsAll(filter.DatePreset) && !isCustom && !Presets.ContainsKey(filter.DatePreset!.Trim()))
            return "DatePreset must be one of: all, 24h, 7d, 30d, 90d, custom.";

        if (!isCustom)
            return filter.DateFrom.HasValue || filter.DateTo.HasValue
                ? "DateFrom and DateTo are only allowed with DatePreset=custom."
                : null;

        if (!filter.DateFrom.HasValue && !filter.DateTo.HasValue)
            return "DatePreset=custom needs DateFrom, DateTo or both.";

        if (filter.DateFrom is { } from && filter.DateTo is { } to)
        {
            var fromUtc = ToUtc(from);
            var toUtc = ToUtc(to);
            if (toUtc <= fromUtc)
                return "DateTo must be after DateFrom.";
            if (toUtc - fromUtc > MaxCustomSpan)
                return "The custom date range can be at most 366 days.";
        }

        return null;
    }
}
