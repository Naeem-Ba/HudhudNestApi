using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Newsletter;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Newsletter (marketing e-mail) consent: double opt-in request, confirmation, and unsubscribe without sign-in.
/// Separate from the Terms/Privacy acceptance (ConsentRecords) on purpose. Answers never reveal whether an address is
/// known: a request always returns 202 with the same body.
/// </summary>
[ApiController]
[Route("api/newsletter")]
public sealed class NewsletterController : ControllerBase
{
    private readonly ISender _sender;

    public NewsletterController(ISender sender) => _sender = sender;

    // POST /api/newsletter/subscriptions — public form (or a signed-in user). Sends the confirmation e-mail.
    [HttpPost("subscriptions")]
    [AllowAnonymous] // Public newsletter form; abuse is bounded by "newsletter-public".
    [EnableRateLimiting("newsletter-public")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Subscribe([FromBody] NewsletterSubscribeRequest dto, CancellationToken ct)
    {
        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : null;

        await _sender.Send(
            new RequestNewsletterSubscriptionCommand(
                dto.Email,
                userId,
                dto.Language,
                dto.PolicyVersion,
                dto.Consent,
                dto.Source ?? ConsentSource.Web,
                userId is null ? ConsentMethod.UncheckedCheckbox : ConsentMethod.AccountSettings),
            ct);

        return Accepted(new { status = "confirmation_requested" });
    }

    // POST /api/newsletter/confirm — the double opt-in link opens the app page, which posts the token here.
    [HttpPost("confirm")]
    [AllowAnonymous] // Token-bound; abuse is bounded by "newsletter-public".
    [EnableRateLimiting("newsletter-public")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Confirm([FromBody] NewsletterTokenRequest dto, CancellationToken ct)
    {
        var outcome = await _sender.Send(new ConfirmNewsletterSubscriptionCommand(dto.Token ?? string.Empty, dto.Source ?? ConsentSource.Web), ct);
        return outcome == NewsletterConfirmOutcome.InvalidOrExpired
            ? BadRequest(new { status = "invalid_or_expired" })
            : Ok(new { status = outcome == NewsletterConfirmOutcome.Confirmed ? "confirmed" : "already_active" });
    }

    // POST /api/newsletter/unsubscribe — from the unsubscribe page; no sign-in needed.
    [HttpPost("unsubscribe")]
    [AllowAnonymous] // Token-bound; abuse is bounded by "newsletter-public".
    [EnableRateLimiting("newsletter-public")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Unsubscribe([FromBody] NewsletterTokenRequest dto, CancellationToken ct)
    {
        var outcome = await _sender.Send(new UnsubscribeNewsletterCommand(dto.Token ?? string.Empty, dto.Source ?? ConsentSource.Web), ct);
        return outcome == NewsletterUnsubscribeOutcome.InvalidToken
            ? BadRequest(new { status = "invalid_token" })
            : Ok(new { status = "unsubscribed" });
    }

    // POST /api/newsletter/unsubscribe/one-click?token=… — RFC 8058 target of the List-Unsubscribe-Post header that
    // mail clients call directly. Always 200 so a client never retries or reveals anything.
    [HttpPost("unsubscribe/one-click")]
    [AllowAnonymous] // Token-bound; abuse is bounded by "newsletter-public".
    [EnableRateLimiting("newsletter-public")]
    [IgnoreAntiforgeryToken]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> OneClickUnsubscribe([FromQuery] string? token, CancellationToken ct)
    {
        await _sender.Send(new UnsubscribeNewsletterCommand(token ?? string.Empty, ConsentSource.Web), ct);
        return Ok();
    }

    // GET /api/newsletter/me — the signed-in user's own status (never a token).
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMine(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        return Ok(await _sender.Send(new GetMyNewsletterStatusQuery(userId), ct));
    }

    // DELETE /api/newsletter/me — withdraw from Settings. Takes effect at once.
    [HttpDelete("me")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> UnsubscribeMine([FromQuery] ConsentSource? source, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        var changed = await _sender.Send(new UnsubscribeMyNewsletterCommand(userId, source ?? ConsentSource.Web), ct);
        return Ok(new { withdrawnCount = changed });
    }
}

public sealed record NewsletterSubscribeRequest(
    string Email,
    bool Consent,
    string PolicyVersion,
    string? Language = null,
    ConsentSource? Source = null);

public sealed record NewsletterTokenRequest(string? Token, ConsentSource? Source = null);
