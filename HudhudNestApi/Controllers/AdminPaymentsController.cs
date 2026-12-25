using HudhudNestApi.Application.Administration;
using HudhudNestApi.Security.RegionalAdministration;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Payments;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Payments.Services;
using HudhudNestApi.Security;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Finance back office for electronic payments. Reading needs <see cref="PaymentPolicies.Read"/>, anything that changes
/// state needs <see cref="PaymentPolicies.Manage"/>.
///
/// There is NO action that marks an order paid, refunded or delivered by hand. An order becomes paid only when the
/// provider says so (signed webhook, or a status query the server makes itself); "re-sync" asks the provider again, it
/// does not decide. An administrator can look, annotate, decide refunds, re-run a stored event and choose which providers
/// are offered — and every one of those is written to the append-only audit log.
/// </summary>
[ApiController]
[Route("api/admin/payments")]
public sealed class AdminPaymentsController : ControllerBase
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(30);

    private readonly IPaymentAdminQueries _queries;
    private readonly IPaymentAdminService _admin;
    private readonly IPaymentRefundService _refunds;

    public AdminPaymentsController(IPaymentAdminQueries queries, IPaymentAdminService admin, IPaymentRefundService refunds)
    {
        _queries = queries; _admin = admin; _refunds = refunds;
    }

    // ── read ────────────────────────────────────────────────────────────────────────────────────
    [HttpGet("dashboard")]
    [Authorize(Policy = PaymentPolicies.Read)]
    [ProducesResponseType(typeof(PaymentDashboardDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Dashboard([FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        var (f, t) = Range(from, to);
        return Ok(await _queries.GetDashboardAsync(f, t, StaleAfter, ct));
    }

    [HttpGet("orders")]
    [Authorize(Policy = PaymentPolicies.Read)]
    [ProducesResponseType(typeof(PagedResult<AdminOrderRowDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Orders(
        [FromQuery] string? status, [FromQuery] string? product, [FromQuery] string? provider, [FromQuery] string? currency,
        [FromQuery] Guid? userId, [FromQuery] string? search, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
        => Ok(await _queries.GetOrdersAsync(
            new AdminOrderFilter(status, product, provider, currency, userId, search, from, to, page, pageSize), ct));

    [HttpGet("orders/{orderId:guid}")]
    [Authorize(Policy = PaymentPolicies.Read)]
    [ProducesResponseType(typeof(AdminOrderDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Order(Guid orderId, CancellationToken ct)
        => Ok(await _admin.GetOrderDetailAsync(orderId, ct));

    [HttpGet("subscriptions")]
    [Authorize(Policy = PaymentPolicies.Read)]
    public async Task<IActionResult> Subscriptions([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
        => Ok(await _queries.GetSubscriptionsAsync(status, page, pageSize, ct));

    [HttpGet("refunds")]
    [Authorize(Policy = PaymentPolicies.Read)]
    public async Task<IActionResult> Refunds([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
        => Ok(await _queries.GetRefundsAsync(status, page, pageSize, ct));

    [HttpGet("webhooks")]
    [Authorize(Policy = PaymentPolicies.Read)]
    public async Task<IActionResult> Webhooks([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
        => Ok(await _queries.GetWebhooksAsync(status, null, page, pageSize, ct));

    [HttpGet("audit")]
    [Authorize(Policy = PaymentPolicies.Read)]
    public async Task<IActionResult> Audit([FromQuery] Guid? orderId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => Ok(await _queries.GetAuditAsync(orderId, page, pageSize, ct));

    [HttpGet("reports")]
    [Authorize(Policy = PaymentPolicies.Read)]
    [ProducesResponseType(typeof(PaymentReportDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Report([FromQuery] string groupBy = "day", [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null, CancellationToken ct = default)
    {
        var (f, t) = Range(from, to);
        return Ok(await _queries.GetReportAsync(groupBy, f, t, ct));
    }

    [HttpGet("providers")]
    [Authorize(Policy = PaymentPolicies.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<AdminProviderDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Providers(CancellationToken ct)
        => Ok(await _admin.GetProvidersAsync(ct));

    // ── change ──────────────────────────────────────────────────────────────────────────────────
    [HttpPut("providers/{code}")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AdminProviderDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateProvider(string code, [FromBody] UpdateProviderRequest request, CancellationToken ct)
        => Ok(await _admin.UpdateProviderAsync(AdminId(), code, request, ct));

    [HttpPost("orders/{orderId:guid}/notes")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    public async Task<IActionResult> AddNote(Guid orderId, [FromBody] AdminDecisionRequest body, CancellationToken ct)
    {
        await _admin.AddNoteAsync(AdminId(), orderId, body.Note ?? string.Empty, ct);
        return NoContent();
    }

    // Asks the provider for the order's real status and applies the answer. Never marks anything paid on its own authority.
    [HttpPost("orders/{orderId:guid}/resync")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    public async Task<IActionResult> Resync(Guid orderId, CancellationToken ct)
        => Ok(new { outcome = (await _admin.ResyncOrderAsync(AdminId(), orderId, ct)).ToString() });

    [HttpPost("reconcile")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(ReconciliationResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reconcile(CancellationToken ct)
        => Ok(await _admin.RunReconciliationAsync(AdminId(), ct));

    [HttpPost("webhooks/{eventId:guid}/reprocess")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    public async Task<IActionResult> Reprocess(Guid eventId, CancellationToken ct)
    {
        await _admin.ReprocessWebhookAsync(AdminId(), eventId, ct);
        return NoContent();
    }

    // Refund decisions. The provider is called by the service on approval; "succeeded" is recorded only on the provider's answer.
    [HttpPost("orders/{orderId:guid}/refunds")]
    [RefusesConflict(CentralSubject.PaymentOrder, "orderId")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(PaymentRefundDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateRefund(Guid orderId, [FromBody] AdminRefundRequest body, CancellationToken ct)
        => Ok(await _refunds.RequestAsAdminAsync(AdminId(), orderId, body.Amount, body.Reason, ct));

    [HttpPost("refunds/{refundId:guid}/approve")]
    [RefusesConflict(CentralSubject.PaymentRefund, "refundId")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    public async Task<IActionResult> ApproveRefund(Guid refundId, [FromBody] AdminDecisionRequest body, CancellationToken ct)
        => Ok(await _refunds.ApproveAsync(AdminId(), refundId, body.Note, ct));

    [HttpPost("refunds/{refundId:guid}/reject")]
    [RefusesConflict(CentralSubject.PaymentRefund, "refundId")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    public async Task<IActionResult> RejectRefund(Guid refundId, [FromBody] AdminDecisionRequest body, CancellationToken ct)
        => Ok(await _refunds.RejectAsync(AdminId(), refundId, body.Note, ct));

    [HttpPost("refunds/{refundId:guid}/retry")]
    [RefusesConflict(CentralSubject.PaymentRefund, "refundId")]
    [Authorize(Policy = PaymentPolicies.Manage)]
    [EnableRateLimiting("user-write")]
    public async Task<IActionResult> RetryRefund(Guid refundId, CancellationToken ct)
        => Ok(await _refunds.RetryAsync(AdminId(), refundId, ct));

    private Guid AdminId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : throw new UnauthorizedAccessException("Missing user id claim.");

    private static (DateTime From, DateTime To) Range(DateTime? from, DateTime? to)
    {
        var end = (to ?? DateTime.UtcNow.Date.AddDays(1)).ToUniversalTime();
        var start = (from ?? end.AddDays(-30)).ToUniversalTime();
        if (start >= end) start = end.AddDays(-30);
        if ((end - start).TotalDays > 366) start = end.AddDays(-366);
        return (start, end);
    }
}
