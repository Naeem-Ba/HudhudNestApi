using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Listings.Views;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Listing view counter. A "view" is the detail page being opened, reported by the client once per
/// page open - never by the GET that fetches the listing (those are output-cached, called by search
/// cards' prefetching, crawlers and the owner's own edit screens, so they say nothing about a person
/// looking at the page). The client never sends a count; the server decides what counts.
/// </summary>
[ApiController]
public sealed class ListingViewsController : ControllerBase
{
    public const string VisitorHeader = AudienceRequest.VisitorHeader;
    public const string TestTrafficHeader = AudienceRequest.TestTrafficHeader;

    private readonly ISender _mediator;
    private readonly IConfiguration _configuration;

    public ListingViewsController(ISender mediator, IConfiguration configuration)
    {
        _mediator = mediator;
        _configuration = configuration;
    }

    // POST /api/properties/{id}/views
    [HttpPost("~/api/properties/{id:guid}/views")]
    [AllowAnonymous]
    [EnableRateLimiting("listing-views")]
    [ProducesResponseType(typeof(ListingViewResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public Task<IActionResult> RecordPropertyView(Guid id, CancellationToken ct)
        => Record(ListingKind.Property, id, ct);

    // POST /api/short-stay/listings/{id}/views
    [HttpPost("~/api/short-stay/listings/{id:guid}/views")]
    [AllowAnonymous]
    [EnableRateLimiting("listing-views")]
    [ProducesResponseType(typeof(ListingViewResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public Task<IActionResult> RecordShortStayView(Guid id, CancellationToken ct)
        => Record(ListingKind.ShortStay, id, ct);

    // GET /api/listing-views/stats?scope=mine|agency
    [HttpGet("~/api/listing-views/stats")]
    [Authorize]
    [ProducesResponseType(typeof(ListingViewStatsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetStats([FromQuery] string? scope, CancellationToken ct)
    {
        if (GetUserId() is not { } userId)
            return Unauthorized();

        var result = await _mediator.Send(
            new GetListingViewStatsQuery(userId, User.IsInRole(RoleNames.AgencyOwner), scope ?? GetListingViewStatsQueryHandler.ScopeMine), ct);
        return Ok(result);
    }

    // GET /api/listing-views/{kind}/{id}/trend?days=30
    [HttpGet("~/api/listing-views/{kind}/{id:guid}/trend")]
    [Authorize]
    [ProducesResponseType(typeof(ListingViewTrendDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTrend(string kind, Guid id, [FromQuery] int days = 30, CancellationToken ct = default)
    {
        if (GetUserId() is not { } userId)
            return Unauthorized();

        if (!Enum.TryParse<ListingKind>(kind, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
            return BadRequest(new { message = "kind must be 'property' or 'shortstay'." });

        var result = await _mediator.Send(
            new GetListingViewTrendQuery(parsed, id, userId, User.IsInRole(RoleNames.Admin), User.IsInRole(RoleNames.AgencyOwner), days), ct);
        return Ok(result);
    }

    private async Task<IActionResult> Record(ListingKind kind, Guid id, CancellationToken ct)
    {
        var audience = AudienceRequest.From(HttpContext, _configuration);

        var result = await _mediator.Send(
            new RecordListingViewCommand(
                kind,
                id,
                audience.UserId,
                audience.IsAdmin,
                audience.VisitorToken,
                audience.Fingerprint,
                audience.IsAutomated,
                audience.IsTestTraffic),
            ct);

        // Never cacheable: the answer is per request.
        Response.Headers.CacheControl = "no-store";
        return Ok(result);
    }

    private Guid? GetUserId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>The honest-bot filter, shared with the office events; kept here for existing callers.</summary>
    internal static bool IsAutomatedClient(string? userAgent) => AudienceRequest.IsAutomatedClient(userAgent);
}
