using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Payments.Services;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Where payment providers report what happened. Anonymous by nature: the provider's SIGNATURE is the credential, and it
/// is checked by that provider's adapter before anything is stored or acted on. The body is read raw (a signature covers
/// the exact bytes, so it must never pass through model binding), capped at 64 KB, and rate limited.
///
/// Answers: 200 for an accepted or already-seen event (so the provider stops retrying), 400 for a call that failed
/// verification (nothing stored), 404 for an unknown provider. No answer ever says WHY verification failed.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/payments/webhooks")]
public sealed class PaymentWebhooksController : ControllerBase
{
    private const int MaxBodyBytes = 64 * 1024;

    private readonly IPaymentWebhookProcessor _processor;

    public PaymentWebhooksController(IPaymentWebhookProcessor processor) => _processor = processor;

    [HttpPost("{provider}")]
    [EnableRateLimiting("payment-webhooks")]
    [RequestSizeLimit(MaxBodyBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> Receive(string provider, CancellationToken ct)
    {
        if (provider.Length > 40) return NotFound();

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await Request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes) return StatusCode(StatusCodes.Status413PayloadTooLarge);
            buffer.Write(chunk, 0, read);
        }
        var body = Encoding.UTF8.GetString(buffer.ToArray());

        var headers = Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        var correlation = HttpContext.Items["CorrelationId"] as string ?? HttpContext.TraceIdentifier;
        if (correlation.Length > 64) correlation = correlation[..64];

        var outcome = await _processor.ReceiveAsync(provider, body, headers, correlation, ct);
        return outcome switch
        {
            WebhookReceiveOutcome.Accepted or WebhookReceiveOutcome.Duplicate => Ok(new { received = true }),
            WebhookReceiveOutcome.UnknownProvider => NotFound(),
            _ => BadRequest(new { received = false }),
        };
    }
}
