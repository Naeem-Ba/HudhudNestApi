namespace HudhudNestApi.Application.Payments.Dtos;

public sealed record PaymentCatalogDto(
    bool Enabled,
    IReadOnlyList<PaymentProviderOptionDto> Providers,
    string TermsVersion,
    int RefundRequestWindowDays);

public sealed record PaymentProviderOptionDto(
    string Code,
    string DisplayName,
    bool IsSandbox,
    bool HostedCheckout,
    bool Cards,
    bool Wallets,
    bool QrCode,
    bool Recurring,
    IReadOnlyList<string> Currencies);

public sealed record PaymentQuoteDto(
    string ProductType,
    string? ProductCode,
    Guid? PropertyId,
    string Description,
    string Interval,
    string CurrencyCode,
    decimal UnitAmount,
    decimal DiscountAmount,
    decimal TaxRatePercent,
    decimal TaxAmount,
    decimal TotalAmount,
    decimal TotalAmountUsd,
    decimal ExchangeRateToUsd,
    string PriceSource,
    bool PricesIncludeTax);

public sealed record PaymentOrderDto(
    Guid Id,
    string OrderNumber,
    string Status,
    string ProductType,
    string? ProductCode,
    Guid? PropertyId,
    string Description,
    string Interval,
    string CurrencyCode,
    decimal UnitAmount,
    decimal DiscountAmount,
    decimal TaxRatePercent,
    decimal TaxAmount,
    decimal TotalAmount,
    decimal RefundedAmount,
    string? ProviderCode,
    string? CheckoutUrl,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    DateTime? PaidAt,
    string? FailureCode,
    string? EntitlementStatus,
    string? EntitlementFailureReason,
    bool IsRenewal,
    Guid? InvoiceId,
    bool CanCancel,
    bool CanRequestRefund,
    bool IsSandbox);

public sealed record PaymentInvoiceDto(
    Guid Id,
    string Number,
    string Kind,
    Guid OrderId,
    string OrderNumber,
    string SellerName,
    string SellerAddress,
    string? SellerTaxId,
    string SellerCountry,
    string CustomerName,
    string? CustomerCountry,
    string Description,
    string CurrencyCode,
    decimal NetAmount,
    decimal TaxRatePercent,
    decimal TaxAmount,
    decimal GrossAmount,
    DateTime IssuedAt,
    DateTime? PaymentDate,
    string? PaymentReference,
    DateTime? PeriodStart,
    DateTime? PeriodEnd);

public sealed record PaymentSubscriptionDto(
    Guid Id,
    string PlanTier,
    string Interval,
    string Status,
    DateTime CurrentPeriodStart,
    DateTime CurrentPeriodEnd,
    bool CancelAtPeriodEnd,
    bool AutoRenew,
    string RenewalAuthorization,
    DateTime? ConsentAcceptedAt,
    decimal? ConsentAmount,
    string? ConsentCurrencyCode,
    string? PendingPlanTier,
    DateTime? GraceEndsAt,
    DateTime? NextRenewalAttemptAt,
    int RenewalAttempts);

public sealed record PaymentRefundDto(
    Guid Id,
    Guid OrderId,
    string OrderNumber,
    decimal Amount,
    string CurrencyCode,
    string Status,
    string Source,
    string Reason,
    string? DecisionNote,
    string? FailureReason,
    DateTime CreatedAt,
    DateTime? ProcessedAt);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

// ── commands ────────────────────────────────────────────────────────────────────────────────────
public sealed record RenewalConsentInput(bool Accepted, string? TermsVersion);

public sealed record QuoteRequest(
    string ProductType,
    string? PlanTier,
    Guid? PropertyId,
    string Interval,
    string CurrencyCode,
    string? BillingCountry);

public sealed record CreateOrderRequest(
    string ProductType,
    string? PlanTier,
    Guid? PropertyId,
    string Interval,
    string CurrencyCode,
    string ProviderCode,
    string? BillingCountry,
    string IdempotencyKey,
    RenewalConsentInput? RenewalConsent);

// ── admin ───────────────────────────────────────────────────────────────────────────────────────
public sealed record AdminOrderRowDto(
    Guid Id,
    string OrderNumber,
    Guid UserId,
    string? UserName,
    string ProductType,
    string? ProductCode,
    decimal TotalAmount,
    string CurrencyCode,
    string? ProviderCode,
    string Status,
    DateTime CreatedAt,
    DateTime? PaidAt,
    string? ProviderReference,
    decimal RefundedAmount,
    bool IsSandbox);

public sealed record AdminOrderDetailDto(
    PaymentOrderDto Order,
    Guid UserId,
    string? UserName,
    string CorrelationId,
    IReadOnlyList<AdminTransactionDto> Transactions,
    IReadOnlyList<PaymentRefundDto> Refunds,
    IReadOnlyList<AdminAuditRowDto> Audit,
    IReadOnlyList<AdminWebhookRowDto> Webhooks);

public sealed record AdminTransactionDto(
    Guid Id,
    string Kind,
    string ProviderCode,
    string ProviderReference,
    string? ProviderPaymentId,
    decimal Amount,
    string CurrencyCode,
    string Status,
    string? RawStatus,
    string? FailureCode,
    DateTime CreatedAt,
    DateTime? SettledAt);

public sealed record AdminAuditRowDto(
    Guid Id,
    DateTime OccurredAt,
    string ActorType,
    Guid? ActorUserId,
    string Action,
    Guid? OrderId,
    Guid? RefundId,
    string? Details,
    string? CorrelationId);

public sealed record AdminWebhookRowDto(
    Guid Id,
    string ProviderCode,
    string ProviderEventId,
    string EventType,
    string Status,
    int Attempts,
    string? LastError,
    DateTime ReceivedAt,
    DateTime? ProcessedAt,
    Guid? OrderId);

public sealed record AdminSubscriptionRowDto(
    Guid Id,
    Guid UserId,
    string? UserName,
    string PlanTier,
    string Interval,
    string Status,
    DateTime CurrentPeriodStart,
    DateTime CurrentPeriodEnd,
    bool CancelAtPeriodEnd,
    bool AutoRenew,
    string RenewalAuthorization,
    int RenewalAttempts,
    DateTime? GraceEndsAt);

public sealed record AdminRefundRowDto(
    Guid Id,
    Guid OrderId,
    string OrderNumber,
    Guid? RequestedByUserId,
    decimal Amount,
    string CurrencyCode,
    string Status,
    string Source,
    string Reason,
    Guid? DecidedByUserId,
    string? DecisionNote,
    string? FailureReason,
    DateTime CreatedAt,
    DateTime? ProcessedAt);

public sealed record AdminProviderDto(
    string Code,
    string DisplayName,
    string Environment,
    bool IsImplemented,
    bool IsAllowedHere,
    bool IsEnabled,
    bool HostedCheckout,
    bool Cards,
    bool Wallets,
    bool QrCode,
    bool Webhooks,
    bool Recurring,
    bool Refunds,
    IReadOnlyList<string> AdapterCurrencies,
    IReadOnlyList<string> Currencies,
    IReadOnlyList<string> Countries,
    string? BusinessApprovalNote,
    DateTime? BusinessApprovedAt,
    string? Notes);

public sealed record UpdateProviderRequest(
    bool IsEnabled,
    IReadOnlyList<string>? Currencies,
    IReadOnlyList<string>? Countries,
    string? BusinessApprovalNote);

public sealed record PaymentDashboardDto(
    DateTime From,
    DateTime To,
    IReadOnlyList<CurrencyTotalDto> RevenueByCurrency,
    decimal RevenueUsd,
    int TotalOrders,
    int Succeeded,
    int Failed,
    int Pending,
    int Expired,
    int Cancelled,
    IReadOnlyList<CurrencyTotalDto> RefundedByCurrency,
    int ActiveSubscriptions,
    int PastDueSubscriptions,
    int FailedWebhooks,
    int OpenRefundRequests,
    int StalePendingOrders,
    int FailedEntitlements);

public sealed record CurrencyTotalDto(string CurrencyCode, decimal Amount, int Count);

public sealed record PaymentReportRowDto(string Key, string? Label, int Orders, int Succeeded, decimal GrossAmount, decimal RefundedAmount, decimal GrossAmountUsd);

public sealed record PaymentReportDto(string GroupBy, DateTime From, DateTime To, IReadOnlyList<PaymentReportRowDto> Rows);

public sealed record AdminRefundRequest(decimal? Amount, string Reason);

public sealed record AdminDecisionRequest(string? Note);

public sealed record ReconciliationResultDto(int Checked, int Resolved, int StillPending, int Failed);

public sealed record SubscriptionChangeRequest(string PlanTier);

public sealed record SubscriptionChangeResultDto(string Mode, PaymentSubscriptionDto? Subscription);
