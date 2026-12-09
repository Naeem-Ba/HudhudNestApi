using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Leads;

namespace HudhudNestApi.Controllers;

/// <summary>
/// A buy or rent request from a visitor who is not signed in (a signed-in visitor's request is simply linked to the
/// account). It is the only anonymous write of the leads system, so it is limited three ways: this endpoint's rate limit,
/// per-client and per-phone caps inside the handler, and a human check that is demanded only on repeated use.
/// The answer carries the reference number and nothing else: no data of the request, of the offices or of other visitors.
/// </summary>
[ApiController]
[Route("api/public-leads")]
public sealed class PublicLeadsController : ControllerBase
{
    /// <summary>32 KB: the 2000-character details at 3 bytes each plus every other field, with room to spare.</summary>
    public const long MaxBodyBytes = 32 * 1024;

    private readonly ISender _sender;

    public PublicLeadsController(ISender sender) => _sender = sender;

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("public-lead-submit")]
    // The largest honest form is a few kilobytes (details are capped at 2000 characters); this anonymous endpoint must not
    // accept anything near the server-wide default of 30 MB, which would let one caller tie up memory and parsing.
    [RequestSizeLimit(MaxBodyBytes)]
    [ProducesResponseType(typeof(PublicLeadResultDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(PublicLeadResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Submit([FromBody] SubmitPublicLeadRequest request, CancellationToken ct)
    {
        if (request is null) return BadRequest(new { message = "Request body is required." });

        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
        var result = await _sender.Send(
            new SubmitPublicLeadCommand(request, userId, HttpContext.Connection.RemoteIpAddress?.ToString()), ct);

        // 200 for a repeat of an earlier submit (same form retried), 201 for a new request.
        return result.Duplicate ? Ok(result) : StatusCode(StatusCodes.Status201Created, result);
    }

    /// <summary>4 KB: two short strings and a short note.</summary>
    public const long MaxTrackBodyBytes = 4 * 1024;

    /// <summary>
    /// The status of one's own request, by reference number and tracking code in the body (never in the URL, so neither lands in a
    /// log, a referrer or the browser history). Anything wrong with the pair is the same 404.
    /// </summary>
    [HttpPost("track")]
    [AllowAnonymous]
    [EnableRateLimiting("public-lead-track")]
    [RequestSizeLimit(MaxTrackBodyBytes)]
    [ProducesResponseType(typeof(PublicLeadTrackingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Track([FromBody] TrackPublicLeadRequest? request, CancellationToken ct)
    {
        if (request is null) return BadRequest(new { message = "Request body is required." });
        NoStore();
        return Ok(await _sender.Send(new TrackPublicLeadQuery(request.ReferenceCode, request.TrackingCode), ct));
    }

    /// <summary>The customer's answer: agreed with an office, no longer needed, still searching, or not satisfied with the contact.</summary>
    [HttpPost("track/action")]
    [AllowAnonymous]
    [EnableRateLimiting("public-lead-track")]
    [RequestSizeLimit(MaxTrackBodyBytes)]
    [ProducesResponseType(typeof(PublicLeadTrackingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> TrackAction([FromBody] TrackPublicLeadActionRequest? request, CancellationToken ct)
    {
        if (request is null) return BadRequest(new { message = "Request body is required." });
        NoStore();
        return Ok(await _sender.Send(new TrackPublicLeadActionCommand(request.ReferenceCode, request.TrackingCode, request.Action, request.Note), ct));
    }

    private void NoStore() => Response.Headers.CacheControl = "no-store";
}
