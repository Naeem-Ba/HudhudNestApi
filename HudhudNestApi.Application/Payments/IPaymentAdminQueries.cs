using HudhudNestApi.Application.Payments.Dtos;

namespace HudhudNestApi.Application.Payments;

public sealed record AdminOrderFilter(
    string? Status,
    string? ProductType,
    string? ProviderCode,
    string? CurrencyCode,
    Guid? UserId,
    string? Search,
    DateTime? From,
    DateTime? To,
    int Page,
    int PageSize);

/// <summary>Read-only projections for the finance administrator. Kept apart from IPaymentStore: these join users and aggregate.</summary>
public interface IPaymentAdminQueries
{
    Task<PagedResult<AdminOrderRowDto>> GetOrdersAsync(AdminOrderFilter filter, CancellationToken ct = default);
    Task<PagedResult<AdminSubscriptionRowDto>> GetSubscriptionsAsync(string? status, int page, int pageSize, CancellationToken ct = default);
    Task<PagedResult<AdminRefundRowDto>> GetRefundsAsync(string? status, int page, int pageSize, CancellationToken ct = default);
    Task<PagedResult<AdminWebhookRowDto>> GetWebhooksAsync(string? status, Guid? orderId, int page, int pageSize, CancellationToken ct = default);
    Task<PagedResult<AdminAuditRowDto>> GetAuditAsync(Guid? orderId, int page, int pageSize, CancellationToken ct = default);
    Task<PaymentDashboardDto> GetDashboardAsync(DateTime from, DateTime to, TimeSpan staleAfter, CancellationToken ct = default);
    Task<PaymentReportDto> GetReportAsync(string groupBy, DateTime from, DateTime to, CancellationToken ct = default);
    Task<string?> GetUserNameAsync(Guid userId, CancellationToken ct = default);
}
