using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Listings.Queries.GetListingTranslation;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Domain.Listings.Translations;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Automatic translation of a listing's title and description. Opening a listing calls this once per
/// language; the answer is stored permanently, so later calls (any user, any device) are a database read.
/// Deliberately not output-cached: it must reflect an edit or deletion immediately, and the stored row
/// is the cache. Never needed for the listing itself to load - the detail endpoint is unchanged.
/// </summary>
[ApiController]
public sealed class ListingTranslationsController : ControllerBase
{
    private readonly ISender _mediator;
    private readonly IOptionsMonitor<ListingTranslationOptions> _options;

    public ListingTranslationsController(ISender mediator, IOptionsMonitor<ListingTranslationOptions> options)
    {
        _mediator = mediator;
        _options = options;
    }

    // POST (not GET): a first call may create the translation and spend provider quota, so it must
    // not be triggered by prefetchers or link previews.
    [HttpPost("api/properties/{id:guid}/translation")]
    [AllowAnonymous]
    [EnableRateLimiting("listing-translation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Ensure(Guid id, [FromQuery] string? lang, CancellationToken ct)
        => Run(ListingRef.ForProperty(id), lang, ct);

    [HttpPost("api/short-stay/listings/{id:guid}/translation")]
    [AllowAnonymous]
    [EnableRateLimiting("listing-translation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> EnsureShortStay(Guid id, [FromQuery] string? lang, CancellationToken ct)
        => Run(ListingRef.ForShortStay(id), lang, ct);

    /// <summary>
    /// Titles of the listings on screen (home page, search results, short-stay list) in the visitor's language, so a
    /// visitor sees titles they can read before opening anything. A title is translated once per language and stored,
    /// so only the first visitor of a listing/language pair can cause a provider call; the request itself is a few
    /// ids, and abuse is bounded by the catalogue (each listing/language pair is translated at most once), the
    /// per-client rate limit, <c>MaxTitlesPerRequest</c> and the monthly character limits.
    /// </summary>
    [HttpPost("api/listing-translations/titles")]
    [AllowAnonymous]
    [EnableRateLimiting("listing-title-translation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> EnsureTitles(
        [FromQuery] string? lang, [FromBody] ListingTitlesRequest? request, CancellationToken ct)
    {
        var language = SupportedPreferences.NormalizeLanguage(lang);
        if (language is null)
            return BadRequest(new { message = "lang must be one of: ar, de, en, tr." });

        var items = request?.Items;
        if (items is null || items.Count == 0)
            return BadRequest(new { message = "items must contain at least one listing." });

        var max = Math.Max(1, _options.CurrentValue.MaxTitlesPerRequest);
        if (items.Count > max)
            return BadRequest(new { message = $"items must contain at most {max} listings." });

        var listings = new List<ListingRef>(items.Count);
        foreach (var item in items)
        {
            if (item is null || item.Id == Guid.Empty)
                return BadRequest(new { message = "every item needs a listing id." });

            switch (item.Kind?.Trim().ToLowerInvariant())
            {
                case "property": listings.Add(ListingRef.ForProperty(item.Id)); break;
                case "short-stay": listings.Add(ListingRef.ForShortStay(item.Id)); break;
                default: return BadRequest(new { message = "kind must be one of: property, short-stay." });
            }
        }

        var result = await _mediator.Send(new GetListingTitleTranslationsQuery(listings, language), ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(result);
    }

    private async Task<IActionResult> Run(ListingRef listing, string? lang, CancellationToken ct)
    {
        var language = SupportedPreferences.NormalizeLanguage(lang);
        if (language is null)
            return BadRequest(new { message = "lang must be one of: ar, de, en, tr." });

        var result = await _mediator.Send(new GetListingTranslationQuery(listing, language), ct);
        if (result is null) return NotFound();

        Response.Headers.CacheControl = "no-store";
        return Ok(result);
    }
}

public sealed class ListingTitlesRequest
{
    public List<ListingTitleRef?>? Items { get; set; }
}

public sealed class ListingTitleRef
{
    /// <summary>property | short-stay</summary>
    public string? Kind { get; set; }
    public Guid Id { get; set; }
}
