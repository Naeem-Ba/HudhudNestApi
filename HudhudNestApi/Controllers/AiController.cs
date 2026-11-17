using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Ai;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Hudhud AI, the free property assistant. Stage 0 understands a request with rules (no language model) and answers
/// with listings from the existing public search. Switched off unless <c>HudhudAi:Enabled</c> is true.
///
/// Guests may send messages (<c>HudhudAi:GuestsEnabled</c>) with a small daily allowance; nothing of a guest's
/// conversation is stored. A signed-in user's conversations are stored for the retention period and every read,
/// rating and delete is scoped to the caller: another user's id answers 404. The assistant never decides access:
/// it only runs the same public search an anonymous visitor can run.
/// </summary>
[ApiController]
[Route("api/ai")]
[Authorize]
public sealed class AiController : ControllerBase
{
    private readonly ISender _mediator;

    public AiController(ISender mediator) => _mediator = mediator;

    [HttpGet("status")]
    [AllowAnonymous]
    [EnableRateLimiting("ai-read")]
    [ProducesResponseType(typeof(AiStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken ct)
        => Ok(await _mediator.Send(new GetAiStatusQuery(), ct));

    /// <summary>Remaining messages today (and this month for an account).</summary>
    [HttpGet("usage")]
    [AllowAnonymous]
    [EnableRateLimiting("ai-read")]
    [ProducesResponseType(typeof(AiUsageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Usage(CancellationToken ct)
    {
        var userId = OptionalUserId();
        var result = await _mediator.Send(new GetAiUsageQuery(userId, userId is null ? GuestFingerprint() : null), ct);
        return result.Refusal == AiRefusal.None ? Ok(result.Value) : Refused(result.Refusal, result.Usage);
    }

    /// <summary>A message that starts a new conversation (signed in) or a guest message (nothing stored).</summary>
    [HttpPost("messages")]
    [AllowAnonymous]
    [EnableRateLimiting("ai-chat")]
    [ProducesResponseType(typeof(AiChatResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Send([FromBody] SendAiMessageRequest body, CancellationToken ct)
        => SendCore(null, body, ct);

    /// <summary>A follow-up message in one of the caller's conversations.</summary>
    [HttpPost("conversations/{id:guid}/messages")]
    [EnableRateLimiting("ai-chat")]
    [ProducesResponseType(typeof(AiChatResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> SendInConversation(Guid id, [FromBody] SendAiMessageRequest body, CancellationToken ct)
        => SendCore(id, body, ct);

    [HttpGet("conversations")]
    [EnableRateLimiting("ai-read")]
    [ProducesResponseType(typeof(IReadOnlyList<AiConversationSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> List([FromQuery] int page = 1, CancellationToken ct = default)
    {
        var result = await _mediator.Send(new GetAiConversationsQuery(UserId(), page), ct);
        return result.Refusal == AiRefusal.None ? Ok(result.Value) : Refused(result.Refusal, result.Usage);
    }

    [HttpGet("conversations/{id:guid}")]
    [EnableRateLimiting("ai-read")]
    [ProducesResponseType(typeof(AiConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAiConversationQuery(UserId(), id), ct);
        return result.Refusal == AiRefusal.None ? Ok(result.Value) : Refused(result.Refusal, result.Usage);
    }

    /// <summary>Deletes the conversation and all its messages. Works even while the assistant is switched off.</summary>
    [HttpDelete("conversations/{id:guid}")]
    [EnableRateLimiting("ai-read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var refusal = await _mediator.Send(new DeleteAiConversationCommand(UserId(), id), ct);
        return refusal == AiRefusal.None ? NoContent() : Refused(refusal, null);
    }

    /// <summary>Thumbs up (+1) or down (-1) on one of the assistant's answers.</summary>
    [HttpPost("messages/{id:guid}/feedback")]
    [EnableRateLimiting("ai-read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Feedback(Guid id, [FromBody] AiFeedbackRequest body, CancellationToken ct)
    {
        var refusal = await _mediator.Send(new RateAiMessageCommand(UserId(), id, body.Rating), ct);
        return refusal == AiRefusal.None ? NoContent() : Refused(refusal, null);
    }

    private async Task<IActionResult> SendCore(Guid? conversationId, SendAiMessageRequest body, CancellationToken ct)
    {
        var userId = OptionalUserId();
        var result = await _mediator.Send(new SendAiMessageCommand(
            userId,
            conversationId,
            body.Text ?? string.Empty,
            body.Language,
            body.ClientMessageId,
            body.CompareIds,
            userId is null ? body.PreviousFilter : null,
            userId is null ? GuestFingerprint() : null), ct);

        return result.Refusal == AiRefusal.None ? Ok(result.Value) : Refused(result.Refusal, result.Usage);
    }

    /// <summary>Same body shape as the global error handler: title, status and a stable code the client translates.</summary>
    private ObjectResult Refused(AiRefusal refusal, AiUsageDto? usage)
    {
        var (status, code, title) = refusal switch
        {
            AiRefusal.Disabled => (StatusCodes.Status503ServiceUnavailable, "AI_DISABLED", "Hudhud AI is switched off."),
            AiRefusal.GuestsDisabled => (StatusCodes.Status403Forbidden, "AI_SIGN_IN_REQUIRED", "Sign in to use Hudhud AI."),
            AiRefusal.QuotaDaily => (StatusCodes.Status429TooManyRequests, "AI_QUOTA_DAILY", "Daily message limit reached."),
            AiRefusal.QuotaMonthly => (StatusCodes.Status429TooManyRequests, "AI_QUOTA_MONTHLY", "Monthly message limit reached."),
            AiRefusal.NotFound => (StatusCodes.Status404NotFound, "AI_NOT_FOUND", "Not found."),
            _ => (StatusCodes.Status422UnprocessableEntity, "AI_INVALID", "The request is not valid.")
        };

        if (usage is not null && status == StatusCodes.Status429TooManyRequests)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling((usage.ResetsAtUtc - DateTime.UtcNow).TotalSeconds));
            if (refusal == AiRefusal.QuotaDaily)
                Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return StatusCode(status, new { title, status, code, usage });
    }

    private Guid? OptionalUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    private Guid UserId()
        => OptionalUserId() ?? throw new UnauthorizedAccessException("Missing or invalid authenticated user id claim.");

    /// <summary>
    /// The guest's quota key input: the full client address and the user agent. Only its keyed hash is stored.
    /// A shared address (carrier NAT) with a different browser gets its own allowance; the rate limit bounds the rest.
    /// </summary>
    private string GuestFingerprint()
        => $"{HttpContext.Connection.RemoteIpAddress}|{Request.Headers.UserAgent}";

    public sealed record SendAiMessageRequest(
        string? Text,
        string? Language,
        Guid? ClientMessageId,
        IReadOnlyList<Guid>? CompareIds,
        AiUnderstoodFilter? PreviousFilter);

    public sealed record AiFeedbackRequest(short Rating);
}
