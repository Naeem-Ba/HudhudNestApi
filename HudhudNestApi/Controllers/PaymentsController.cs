using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Application.Payments.Services;

namespace HudhudNestApi.Controllers;

/// <summary>
/// The customer's side of electronic payments. Every action answers only about the signed-in user's own data: the user
/// id comes from the token, never from the request, and an id belonging to someone else answers 404 exactly like an
/// unknown one. The browser is never trusted to say a payment worked — a result page only reads what the server
/// recorded from the provider's signed notification.
/// </summary>
[ApiController]
[Authorize]
[Route("api/payments")]
public sealed class PaymentsController : ControllerBase
{
    private readonly IPaymentOrderService _orders;
    private readonly IPaymentInvoiceService _invoices;
    private readonly IPaymentSubscriptionService _subscriptions;
    private readonly IPaymentRefundService _refunds;
    private readonly ISandboxPaymentSimulator _sandbox;
    private readonly ICurrentUserService _currentUser;

    public PaymentsController(
        IPaymentOrderService orders, IPaymentInvoiceService invoices, IPaymentSubscriptionService subscriptions,
        IPaymentRefundService refunds, ISandboxPaymentSimulator sandbox, ICurrentUserService currentUser)
    {
        _orders = orders; _invoices = invoices; _subscriptions = subscriptions; _refunds = refunds;
        _sandbox = sandbox; _currentUser = currentUser;
    }

    // GET /api/payments/catalog?currency=USD&country=DE — which providers can be offered right now (empty while payments are off).
    // Anonymous by the owner's decision (audit R-15, 2026-11-17): the pricing page asks before sign-in whether a paid plan
    // goes to the online checkout. The answer holds no user data or secrets (on/off, provider names, currencies, terms).
    [HttpGet("catalog")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(PaymentCatalogDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Catalog([FromQuery] string? currency, [FromQuery] string? country, CancellationToken ct)
        => Ok(await _orders.GetCatalogAsync(currency, country, ct));

    // POST /api/payments/quote — the server's price for what the user is about to buy. The client displays it, never computes it.
    [HttpPost("quote")]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(PaymentQuoteDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Quote([FromBody] QuoteRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _orders.QuoteAsync(userId, request, ct));
    }

    // POST /api/payments/orders — creates (or, for a repeated idempotency key, returns) the order and opens the provider checkout.
    [HttpPost("orders")]
    [EnableRateLimiting("payments-write")]
    [ProducesResponseType(typeof(PaymentOrderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateOrder([FromBody] CreateOrderRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _orders.CreateOrderAsync(userId, request, CorrelationId(), ct));
    }

    [HttpGet("orders")]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(PagedResult<PaymentOrderDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> MyOrders([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _orders.GetMyOrdersAsync(userId, page, pageSize, ct));
    }

    // The status page polls this. It returns what the SERVER recorded; nothing in the URL or the browser can change it.
    [HttpGet("orders/{orderId:guid}")]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(PaymentOrderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetOrder(Guid orderId, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _orders.GetOrderAsync(userId, orderId, ct));
    }

    [HttpPost("orders/{orderId:guid}/cancel")]
    [EnableRateLimiting("payments-write")]
    [ProducesResponseType(typeof(PaymentOrderDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelOrder(Guid orderId, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _orders.CancelOrderAsync(userId, orderId, ct));
    }

    // ── refunds ─────────────────────────────────────────────────────────────────────────────────
    [HttpPost("orders/{orderId:guid}/refund-request")]
    [EnableRateLimiting("payments-write")]
    [ProducesResponseType(typeof(PaymentRefundDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RequestRefund(Guid orderId, [FromBody] RefundRequestBody body, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _refunds.RequestAsCustomerAsync(userId, orderId, body.Reason ?? string.Empty, ct));
    }

    [HttpGet("refunds")]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(IReadOnlyList<PaymentRefundDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> MyRefunds(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _refunds.GetMineAsync(userId, ct));
    }

    // ── invoices ────────────────────────────────────────────────────────────────────────────────
    [HttpGet("invoices")]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(IReadOnlyList<PaymentInvoiceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> MyInvoices(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _invoices.GetMyInvoicesAsync(userId, ct));
    }

    [HttpGet("invoices/{invoiceId:guid}")]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(PaymentInvoiceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInvoice(Guid invoiceId, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var invoice = await _invoices.GetMyInvoiceAsync(userId, invoiceId, ct);
        return invoice is null ? NotFound() : Ok(invoice);
    }

    // ── subscription ────────────────────────────────────────────────────────────────────────────
    [HttpGet("subscription")]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(PaymentSubscriptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MySubscription(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var sub = await _subscriptions.GetMineAsync(userId, ct);
        return sub is null ? NoContent() : Ok(sub);
    }

    // Stops renewal; what was paid for keeps working until the period ends.
    [HttpPost("subscription/cancel")]
    [EnableRateLimiting("payments-write")]
    [ProducesResponseType(typeof(PaymentSubscriptionDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelSubscription(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _subscriptions.CancelAsync(userId, ct));
    }

    [HttpPost("subscription/resume")]
    [EnableRateLimiting("payments-write")]
    [ProducesResponseType(typeof(PaymentSubscriptionDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResumeSubscription(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _subscriptions.ResumeAsync(userId, ct));
    }

    // Downgrades are scheduled for the period end. An upgrade is bought with a new order (POST /orders), not here.
    [HttpPost("subscription/change")]
    [EnableRateLimiting("payments-write")]
    [ProducesResponseType(typeof(SubscriptionChangeResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeSubscription([FromBody] SubscriptionChangeRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _subscriptions.ChangePlanAsync(userId, request.PlanTier, ct));
    }

    // ── sandbox (development / staging only) ───────────────────────────────────────────────────
    // Plays the sandbox provider's server for the caller's OWN order. Answers 404 in Production.
    [HttpPost("sandbox/orders/{orderId:guid}/simulate")]
    [EnableRateLimiting("payments-write")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Simulate(Guid orderId, [FromBody] SandboxSimulateBody body, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (!Enum.TryParse<SandboxOutcome>(body.Outcome, ignoreCase: true, out var outcome) || !Enum.IsDefined(outcome))
            return BadRequest(new { message = "outcome must be succeeded, failed or cancelled." });

        var result = await _sandbox.SimulateAsync(userId, orderId, outcome, ct);
        return Ok(result);
    }

    public sealed record RefundRequestBody(string? Reason);

    public sealed record SandboxSimulateBody(string Outcome);

    private string CorrelationId()
    {
        var id = HttpContext.Items["CorrelationId"] as string ?? HttpContext.TraceIdentifier;
        return id.Length > 64 ? id[..64] : id;
    }
}
