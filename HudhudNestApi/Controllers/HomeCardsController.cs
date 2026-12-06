using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Controllers;

/// <summary>
/// The smart carousel of the home page: listings matched to the visitor's interest plus the administrators' campaign
/// cards, and the two counters (shown / clicked). Public, because the home page is; what a visitor sees is decided on the
/// server from validated inputs, and the response is never cached by the browser (it depends on the visitor's interest).
/// </summary>
[ApiController]
[Route("api/home-cards")]
public sealed class HomeCardsController : ControllerBase
{
    private readonly ISender _mediator;
    private readonly IConfiguration _configuration;

    public HomeCardsController(ISender mediator, IConfiguration configuration)
    {
        _mediator = mediator;
        _configuration = configuration;
    }

    [HttpGet]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(HomeCardsResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromQuery] HomeCardsRequest request, CancellationToken ct)
    {
        // The answer depends on the visitor's interest: a shared cache or the browser must never reuse it for someone else.
        Response.Headers.CacheControl = "no-store";
        return Ok(await _mediator.Send(new GetHomeCardsQuery(request), ct));
    }

    [HttpPost("{id:guid}/impression")]
    [AllowAnonymous]
    [EnableRateLimiting("marketing-events")]
    [ProducesResponseType(typeof(TrackHomeCardEventResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Impression(Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] TrackBody? body, CancellationToken ct)
        => Track(id, HomeCardEventKind.Impression, body, ct);

    [HttpPost("{id:guid}/click")]
    [AllowAnonymous]
    [EnableRateLimiting("marketing-events")]
    [ProducesResponseType(typeof(TrackHomeCardEventResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Click(Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] TrackBody? body, CancellationToken ct)
        => Track(id, HomeCardEventKind.Click, body, ct);

    private async Task<IActionResult> Track(Guid id, HomeCardEventKind kind, TrackBody? body, CancellationToken ct)
    {
        var audience = AudienceRequest.From(HttpContext, _configuration);
        var result = await _mediator.Send(
            new TrackHomeCardEventCommand(id, kind, body?.Language, body?.Device, body?.GovernorateId, audience), ct);
        return Ok(result);
    }

    /// <summary>Optional context for the statistics only (never changes what is shown).</summary>
    public sealed record TrackBody(string? Language, string? Device, int? GovernorateId);
}
