using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Repositories;

/// <summary>
/// The keyword search of the public list (search audit S01-S03): a listing is found when ONE of the words typed
/// is in its text, or when one of them names a catalog place the listing is in (in any language the catalog
/// knows, so "Damascus", "دمشق" and "Damaskus" find the same listings). Kept separate from
/// <see cref="PropertyRepository"/> so the rule reads in one place; everything here is static and side-effect
/// free, like <see cref="PropertyRepository.ApplyFilter"/>.
/// </summary>
internal static class PropertyKeywordSearch
{
    /// <summary>Most place subtrees one search may widen into (a word that matches dozens of places is too vague to follow).</summary>
    public const int MaxPlacePaths = 20;

    /// <summary>A word shorter than this is matched in the listing text only; as a place name it would match half the catalog.</summary>
    private const int MinPlaceWordLength = 3;

    private const int MaxPlaceWords = 5;

    public static string Pattern(string word) => $"%{SearchTextNormalizer.EscapeLike(word)}%";

    /// <summary>
    /// "The listing's text contains any of the words, or the listing sits inside any of the matched places."
    /// An OR of plain ILIKE tests on the same column, so PostgreSQL answers it with a BitmapOr over the trigram
    /// index instead of reading the table. Null when there is nothing to search for.
    /// </summary>
    public static Expression<Func<Property, bool>>? Eligible(IReadOnlyList<string> words, IReadOnlyList<string>? placePaths)
    {
        var parts = new List<Expression<Func<Property, bool>>>();
        foreach (var word in words)
            parts.Add(TextContains(Pattern(word)));

        foreach (var path in placePaths ?? [])
            parts.Add(InsidePlace(path));

        return parts.Count == 0 ? null : parts.Aggregate(OrElse);
    }

    /// <summary>
    /// Every word of the text must be found (the place typed as text is a filter, not a suggestion). Each word
    /// is one ILIKE test; PostgreSQL combines them with the same trigram index.
    /// </summary>
    public static IQueryable<Property> WhereAllWordsContained(IQueryable<Property> query, IReadOnlyList<string> words)
    {
        foreach (var word in words)
            query = query.Where(TextContains(Pattern(word)));
        return query;
    }

    /// <summary>
    /// How many of the typed words the listing satisfies (a word counts once, whether it is in the text, or
    /// names a place the listing is in: that is only counted once for all places together). Used only to order
    /// results when there are at least two words; with one word every match is equally relevant.
    /// </summary>
    public static Expression<Func<Property, int>>? Relevance(IReadOnlyList<string> words, IReadOnlyList<string>? placePaths)
    {
        if (words.Count < 2)
            return null;

        var patterns = words.Select(Pattern).ToArray();
        Expression<Func<Property, int>> textHits =
            p => patterns.Count(pattern => EF.Functions.ILike(p.SearchText, pattern, "\\"));

        if (placePaths is not { Count: > 0 })
            return textHits;

        var inPlace = placePaths.Select(InsidePlace).Aggregate(OrElse);
        var parameter = textHits.Parameters[0];
        var placeBody = new ParameterReplacer(inPlace.Parameters[0], parameter).Visit(inPlace.Body)!;

        return Expression.Lambda<Func<Property, int>>(
            Expression.Add(textHits.Body, Expression.Condition(placeBody, Expression.Constant(1), Expression.Constant(0))),
            parameter);
    }

    /// <summary>
    /// The catalog places the words name: one query over the (small, trigram-indexed) Locations table, any
    /// language and alias, approved places only. Returns the paths of the matches with places nested inside
    /// another match removed ("دمشق" matches the governorate and "دمشق القديمة" inside it: the governorate's path
    /// already covers it). Empty when no word is long enough to be a place name or nothing matches.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ResolvePlacePathsAsync(
        AppDbContext db, IReadOnlyList<string> words, CancellationToken ct)
        => (await ResolvePlacesAsync(db, words, ct)).Select(place => place.Path).ToList();

    /// <summary>A catalog place a typed word names, with the legacy ids the older listing tables (short stays) store.</summary>
    public sealed record MatchedPlace(
        string Path, LocationType Type, int? LegacyGovernorateId, int? LegacyDistrictId, int? LegacyNeighborhoodId);

    /// <summary>Same query as <see cref="ResolvePlacePathsAsync"/>, keeping what a table without a LocationId needs.</summary>
    public static async Task<IReadOnlyList<MatchedPlace>> ResolvePlacesAsync(
        AppDbContext db, IReadOnlyList<string> words, CancellationToken ct)
    {
        var keys = words
            .Select(word => LocationTextNormalizer.Normalize(word))
            .Where(key => key.Length >= MinPlaceWordLength)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxPlaceWords)
            .ToList();
        if (keys.Count == 0)
            return [];

        var matches = keys
            .Select(key => LocationNameMatches($"%{LocationTextNormalizer.EscapeLike(key)}%"))
            .Aggregate(OrElse);

        // Broadest matches first: they swallow the narrower ones below. The country row is never a search target.
        var found = await db.Locations.AsNoTracking()
            .Where(l => l.ApprovalStatus == LocationApprovalStatus.Approved && l.IsActive && !l.IsArchived && l.Type != LocationType.Country)
            .Where(matches)
            .OrderBy(l => l.Depth).ThenBy(l => l.Id)
            .Select(l => new MatchedPlace(l.Path, l.Type, l.LegacyGovernorateId, l.LegacyDistrictId, l.LegacyNeighborhoodId))
            .Take(200)
            .ToListAsync(ct);

        var kept = new List<MatchedPlace>();
        foreach (var place in found)
        {
            if (kept.Any(parent => place.Path.StartsWith(parent.Path, StringComparison.Ordinal)))
                continue;
            kept.Add(place);
            if (kept.Count == MaxPlacePaths)
                break;
        }

        return kept;
    }

    /// <summary>The body of a lambda with its parameter replaced by <paramref name="into"/>, for composing projections.</summary>
    public static Expression Inline(LambdaExpression lambda, ParameterExpression into)
        => new ParameterReplacer(lambda.Parameters[0], into).Visit(lambda.Body)!;

    private static Expression<Func<Location, bool>> LocationNameMatches(string pattern)
        => l => EF.Functions.Like(l.SearchText, pattern, "\\");

    private static Expression<Func<Property, bool>> TextContains(string pattern)
        => p => EF.Functions.ILike(p.SearchText, pattern, "\\");

    private static Expression<Func<Property, bool>> InsidePlace(string path)
        => p => p.Location != null && p.Location.Path.StartsWith(path);

    internal static Expression<Func<T, bool>> OrElse<T>(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
    {
        var parameter = left.Parameters[0];
        var rightBody = new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body)!;
        return Expression.Lambda<Func<T, bool>>(Expression.OrElse(left.Body, rightBody), parameter);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
