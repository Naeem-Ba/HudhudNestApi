using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Payments;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Domain.Payments.Enums;
using HudhudNestApi.Infrastructure.Payments.Providers;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Payments;

/// <summary>Read-only finance projections (no tracking, no side effects). Every list is paged and capped.</summary>
public sealed class PaymentAdminQueries : IPaymentAdminQueries
{
    private const int MaxPageSize = 100;
    private const int MaxReportOrders = 50_000;

    private static readonly PaymentOrderStatus[] OpenStatuses =
        [PaymentOrderStatus.Created, PaymentOrderStatus.Pending, PaymentOrderStatus.Processing];

    private readonly AppDbContext _db;

    public PaymentAdminQueries(AppDbContext db) => _db = db;

    private static (int Page, int Size) Clamp(int page, int size) => (Math.Max(1, page), Math.Clamp(size, 1, MaxPageSize));

    private static TEnum? ParseEnum<TEnum>(string? value) where TEnum : struct, Enum
        => Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;

    public async Task<PagedResult<AdminOrderRowDto>> GetOrdersAsync(AdminOrderFilter filter, CancellationToken ct = default)
    {
        var (page, size) = Clamp(filter.Page, filter.PageSize);
        var q = _db.PaymentOrders.AsNoTracking().AsQueryable();

        if (ParseEnum<PaymentOrderStatus>(filter.Status) is { } status) q = q.Where(o => o.Status == status);
        if (ParseEnum<PaymentProductType>(filter.ProductType) is { } product) q = q.Where(o => o.ProductType == product);
        if (!string.IsNullOrWhiteSpace(filter.ProviderCode)) { var p = filter.ProviderCode.Trim().ToLowerInvariant(); q = q.Where(o => o.ProviderCode == p); }
        if (!string.IsNullOrWhiteSpace(filter.CurrencyCode)) { var c = filter.CurrencyCode.Trim().ToUpperInvariant(); q = q.Where(o => o.CurrencyCode == c); }
        if (filter.UserId is { } uid) q = q.Where(o => o.UserId == uid);
        if (filter.From is { } from) q = q.Where(o => o.CreatedAt >= from);
        if (filter.To is { } to) q = q.Where(o => o.CreatedAt < to);

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            var like = $"%{EscapeLike(term)}%";
            q = q.Where(o => EF.Functions.ILike(o.OrderNumber, like)
                             || _db.PaymentTransactions.Any(t => t.OrderId == o.Id && EF.Functions.ILike(t.ProviderReference, like)));
        }

        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(o => o.CreatedAt).Skip((page - 1) * size).Take(size)
            .Select(o => new
            {
                o.Id,
                o.OrderNumber,
                o.UserId,
                o.ProductType,
                o.ProductCode,
                o.TotalAmount,
                o.CurrencyCode,
                o.ProviderCode,
                o.Status,
                o.CreatedAt,
                o.PaidAt,
                o.RefundedAmount,
                Reference = _db.PaymentTransactions.Where(t => t.OrderId == o.Id && t.Kind == PaymentTransactionKind.Charge)
                    .OrderByDescending(t => t.CreatedAt).Select(t => t.ProviderReference).FirstOrDefault(),
            })
            .ToListAsync(ct);

        var names = await NamesAsync(rows.Select(r => r.UserId), ct);
        var sandbox = await SandboxCodesAsync(ct);

        return new PagedResult<AdminOrderRowDto>(
            rows.Select(r => new AdminOrderRowDto(
                r.Id, r.OrderNumber, r.UserId, names.GetValueOrDefault(r.UserId), r.ProductType.ToString(), r.ProductCode,
                r.TotalAmount, r.CurrencyCode, r.ProviderCode, r.Status.ToString(), r.CreatedAt, r.PaidAt, r.Reference,
                r.RefundedAmount, r.ProviderCode is not null && sandbox.Contains(r.ProviderCode))).ToList(),
            total, page, size);
    }

    public async Task<PagedResult<AdminSubscriptionRowDto>> GetSubscriptionsAsync(string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var (p, size) = Clamp(page, pageSize);
        var q = _db.PaymentSubscriptions.AsNoTracking().AsQueryable();
        if (ParseEnum<PaymentSubscriptionStatus>(status) is { } s) q = q.Where(x => x.Status == s);

        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(x => x.UpdatedAt).Skip((p - 1) * size).Take(size).ToListAsync(ct);
        var names = await NamesAsync(rows.Select(r => r.UserId), ct);

        return new PagedResult<AdminSubscriptionRowDto>(
            rows.Select(r => new AdminSubscriptionRowDto(
                r.Id, r.UserId, names.GetValueOrDefault(r.UserId), r.PlanTier, r.Interval.ToString(), r.Status.ToString(),
                r.CurrentPeriodStart, r.CurrentPeriodEnd, r.CancelAtPeriodEnd, r.AutoRenew, r.RenewalAuthorization.ToString(),
                r.RenewalAttempts, r.GraceEndsAt)).ToList(),
            total, p, size);
    }

    public async Task<PagedResult<AdminRefundRowDto>> GetRefundsAsync(string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var (p, size) = Clamp(page, pageSize);
        var q = _db.PaymentRefunds.AsNoTracking().AsQueryable();
        if (ParseEnum<RefundStatus>(status) is { } s) q = q.Where(x => x.Status == s);

        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(x => x.CreatedAt).Skip((p - 1) * size).Take(size)
            .Select(r => new
            {
                r,
                OrderNumber = _db.PaymentOrders.Where(o => o.Id == r.OrderId).Select(o => o.OrderNumber).FirstOrDefault(),
            })
            .ToListAsync(ct);

        return new PagedResult<AdminRefundRowDto>(
            rows.Select(x => new AdminRefundRowDto(
                x.r.Id, x.r.OrderId, x.OrderNumber ?? string.Empty, x.r.RequestedByUserId, x.r.Amount, x.r.CurrencyCode,
                x.r.Status.ToString(), x.r.Source.ToString(), x.r.Reason, x.r.DecidedByUserId, x.r.DecisionNote,
                x.r.FailureReason, x.r.CreatedAt, x.r.ProcessedAt)).ToList(),
            total, p, size);
    }

    public async Task<PagedResult<AdminWebhookRowDto>> GetWebhooksAsync(string? status, Guid? orderId, int page, int pageSize, CancellationToken ct = default)
    {
        var (p, size) = Clamp(page, pageSize);
        var q = _db.PaymentWebhookEvents.AsNoTracking().AsQueryable();
        if (ParseEnum<WebhookEventStatus>(status) is { } s) q = q.Where(x => x.Status == s);
        if (orderId is { } oid) q = q.Where(x => x.OrderId == oid);

        var total = await q.CountAsync(ct);
        // The raw payload is intentionally NOT projected: the monitor shows state, not provider bodies.
        var rows = await q.OrderByDescending(x => x.ReceivedAt).Skip((p - 1) * size).Take(size)
            .Select(x => new AdminWebhookRowDto(x.Id, x.ProviderCode, x.ProviderEventId, x.EventType, x.Status.ToString(),
                x.Attempts, x.LastError, x.ReceivedAt, x.ProcessedAt, x.OrderId))
            .ToListAsync(ct);
        return new PagedResult<AdminWebhookRowDto>(rows, total, p, size);
    }

    public async Task<PagedResult<AdminAuditRowDto>> GetAuditAsync(Guid? orderId, int page, int pageSize, CancellationToken ct = default)
    {
        var (p, size) = Clamp(page, pageSize);
        var q = _db.PaymentAuditLogs.AsNoTracking().AsQueryable();
        if (orderId is { } oid) q = q.Where(x => x.OrderId == oid);

        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(x => x.OccurredAt).Skip((p - 1) * size).Take(size)
            .Select(x => new AdminAuditRowDto(x.Id, x.OccurredAt, x.ActorType.ToString(), x.ActorUserId, x.Action, x.OrderId,
                x.RefundId, x.Details, x.CorrelationId))
            .ToListAsync(ct);
        return new PagedResult<AdminAuditRowDto>(rows, total, p, size);
    }

    public async Task<PaymentDashboardDto> GetDashboardAsync(DateTime from, DateTime to, TimeSpan staleAfter, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        var paid = _db.PaymentOrders.AsNoTracking().Where(o => o.PaidAt != null && o.PaidAt >= from && o.PaidAt < to);
        var revenue = await paid.GroupBy(o => o.CurrencyCode)
            .Select(g => new CurrencyTotalDto(g.Key, g.Sum(o => o.TotalAmount), g.Count()))
            .ToListAsync(ct);
        var revenueUsd = await paid.SumAsync(o => (decimal?)o.TotalAmountUsd, ct) ?? 0m;

        var created = _db.PaymentOrders.AsNoTracking().Where(o => o.CreatedAt >= from && o.CreatedAt < to);
        var byStatus = await created.GroupBy(o => new { o.Status, Paid = o.PaidAt != null })
            .Select(g => new { g.Key.Status, g.Key.Paid, Count = g.Count() })
            .ToListAsync(ct);

        int Count(Func<PaymentOrderStatus, bool, bool> pick) => byStatus.Where(x => pick(x.Status, x.Paid)).Sum(x => x.Count);

        var refunded = await _db.PaymentRefunds.AsNoTracking()
            .Where(r => r.Status == RefundStatus.Succeeded && r.ProcessedAt != null && r.ProcessedAt >= from && r.ProcessedAt < to)
            .GroupBy(r => r.CurrencyCode)
            .Select(g => new CurrencyTotalDto(g.Key, g.Sum(r => r.Amount), g.Count()))
            .ToListAsync(ct);

        var staleBefore = now - staleAfter;

        return new PaymentDashboardDto(
            from, to, revenue, revenueUsd,
            byStatus.Sum(x => x.Count),
            Count((_, paidFlag) => paidFlag),
            Count((s, paidFlag) => !paidFlag && s == PaymentOrderStatus.Failed),
            Count((s, paidFlag) => !paidFlag && OpenStatuses.Contains(s)),
            Count((s, paidFlag) => !paidFlag && s == PaymentOrderStatus.Expired),
            Count((s, paidFlag) => !paidFlag && s == PaymentOrderStatus.Cancelled),
            refunded,
            await _db.PaymentSubscriptions.CountAsync(s => s.Status == PaymentSubscriptionStatus.Active, ct),
            await _db.PaymentSubscriptions.CountAsync(s => s.Status == PaymentSubscriptionStatus.PastDue, ct),
            await _db.PaymentWebhookEvents.CountAsync(e => e.Status == WebhookEventStatus.Failed || e.Status == WebhookEventStatus.DeadLetter, ct),
            await _db.PaymentRefunds.CountAsync(r => r.Status == RefundStatus.Requested, ct),
            await _db.PaymentOrders.CountAsync(o => OpenStatuses.Contains(o.Status) && o.CreatedAt <= staleBefore, ct),
            await _db.PaymentEntitlements.CountAsync(e => e.Status == EntitlementStatus.Failed, ct));
    }

    public async Task<PaymentReportDto> GetReportAsync(string groupBy, DateTime from, DateTime to, CancellationToken ct = default)
    {
        var mode = (groupBy ?? "day").Trim().ToLowerInvariant();
        if (mode is not ("day" or "month" or "product" or "provider" or "status"))
            mode = "day";

        // Money of different currencies is never added together: rows are (group, currency); only the USD column is comparable.
        var orders = await _db.PaymentOrders.AsNoTracking()
            .Where(o => o.CreatedAt >= from && o.CreatedAt < to)
            .Select(o => new { o.CreatedAt, o.ProductType, o.ProviderCode, o.Status, o.CurrencyCode, o.TotalAmount, o.TotalAmountUsd, o.RefundedAmount, Paid = o.PaidAt != null })
            .Take(MaxReportOrders)
            .ToListAsync(ct);

        string Key(PaymentOrderStatus status, DateTime at, PaymentProductType product, string? provider) => mode switch
        {
            "day" => at.ToString("yyyy-MM-dd"),
            "month" => at.ToString("yyyy-MM"),
            "product" => product.ToString(),
            "provider" => provider ?? "(none)",
            _ => status.ToString(),
        };

        var rows = orders
            .GroupBy(o => (Key: Key(o.Status, o.CreatedAt, o.ProductType, o.ProviderCode), o.CurrencyCode))
            .OrderBy(g => g.Key.Key).ThenBy(g => g.Key.CurrencyCode)
            .Select(g => new PaymentReportRowDto(
                g.Key.Key, g.Key.CurrencyCode, g.Count(), g.Count(o => o.Paid),
                g.Where(o => o.Paid).Sum(o => o.TotalAmount), g.Sum(o => o.RefundedAmount),
                g.Where(o => o.Paid).Sum(o => o.TotalAmountUsd)))
            .ToList();

        return new PaymentReportDto(mode, from, to, rows);
    }

    public async Task<string?> GetUserNameAsync(Guid userId, CancellationToken ct = default)
        => (await NamesAsync([userId], ct)).GetValueOrDefault(userId);

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        if (distinct.Count == 0) return [];
        var rows = await _db.UserAccounts.AsNoTracking().IgnoreQueryFilters()
            .Where(u => distinct.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.FirstName, u.LastName })
            .ToListAsync(ct);
        return rows.ToDictionary(
            u => u.Id,
            u => !string.IsNullOrWhiteSpace(u.DisplayName) ? u.DisplayName! : $"{u.FirstName} {u.LastName}".Trim());
    }

    private async Task<HashSet<string>> SandboxCodesAsync(CancellationToken ct)
        => (await _db.PaymentProviderSettings.AsNoTracking().Where(s => s.Environment == PaymentEnvironment.Sandbox).Select(s => s.Code).ToListAsync(ct))
            .Append(TestPaymentProvider.ProviderCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string EscapeLike(string value) => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
