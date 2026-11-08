using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Commands.RequestFeaturedListing;
using HudhudNestApi.Application.Listings.Commands.RequestListingExtension;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

public interface IPaymentOrderService
{
    Task<PaymentCatalogDto> GetCatalogAsync(string? currencyCode, string? country, CancellationToken ct = default);
    Task<PaymentQuoteDto> QuoteAsync(Guid userId, QuoteRequest request, CancellationToken ct = default);
    Task<PaymentOrderDto> CreateOrderAsync(Guid userId, CreateOrderRequest request, string correlationId, CancellationToken ct = default);
    Task<PaymentOrderDto> GetOrderAsync(Guid userId, Guid orderId, CancellationToken ct = default);
    Task<PagedResult<PaymentOrderDto>> GetMyOrdersAsync(Guid userId, int page, int pageSize, CancellationToken ct = default);
    Task<PaymentOrderDto> CancelOrderAsync(Guid userId, Guid orderId, CancellationToken ct = default);
    Task<PaymentOrderDto> ToDtoAsync(PaymentOrder order, CancellationToken ct = default);
}

public sealed class PaymentOrderService : IPaymentOrderService
{
    private const int MaxOpenOrdersPerUser = 5;

    private readonly IPaymentStore _store;
    private readonly IPaymentPricingService _pricing;
    private readonly IPaymentProviderCatalog _providers;
    private readonly IPaymentProviderRegistry _registry;
    private readonly IPaymentOptionsAccessor _options;
    private readonly IUserAccountRepository _accounts;
    private readonly IUnitOfWork _uow;
    private readonly ISender _sender;
    private readonly PaymentAuditWriter _audit;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentOrderService> _logger;

    public PaymentOrderService(
        IPaymentStore store, IPaymentPricingService pricing, IPaymentProviderCatalog providers,
        IPaymentProviderRegistry registry, IPaymentOptionsAccessor options, IUserAccountRepository accounts,
        IUnitOfWork uow, ISender sender, PaymentAuditWriter audit, TimeProvider clock, ILogger<PaymentOrderService> logger)
    {
        _store = store; _pricing = pricing; _providers = providers; _registry = registry; _options = options;
        _accounts = accounts; _uow = uow; _sender = sender; _audit = audit; _clock = clock; _logger = logger;
    }

    public async Task<PaymentCatalogDto> GetCatalogAsync(string? currencyCode, string? country, CancellationToken ct = default)
    {
        var o = _options.Value;
        if (!o.Enabled)
            return new PaymentCatalogDto(false, [], o.TermsVersion, o.RefundRequestWindowDays);

        var usable = await _providers.GetUsableAsync(currencyCode, country, ct);
        return new PaymentCatalogDto(
            true,
            usable.Select(u => new PaymentProviderOptionDto(
                u.Provider.Code, u.Provider.DisplayName, u.Provider.Environment == PaymentEnvironment.Sandbox,
                u.Capabilities.HostedCheckout, u.Capabilities.Cards, u.Capabilities.Wallets, u.Capabilities.QrCode,
                u.Capabilities.RecurringPayments, u.Currencies)).ToList(),
            o.TermsVersion, o.RefundRequestWindowDays);
    }

    public async Task<PaymentQuoteDto> QuoteAsync(Guid userId, QuoteRequest request, CancellationToken ct = default)
    {
        EnsureEnabled();
        var p = await _pricing.QuoteAsync(userId, request, ct);
        return new PaymentQuoteDto(
            p.ProductType.ToString(), p.ProductCode, p.PropertyId, p.Description, p.Interval.ToString(), p.CurrencyCode,
            p.UnitAmount, p.DiscountAmount, p.TaxRatePercent, p.TaxAmount, p.TotalAmount, p.TotalAmountUsd,
            p.ExchangeRateToUsd, p.PriceSource, p.PricesIncludeTax);
    }

    public async Task<PaymentOrderDto> CreateOrderAsync(Guid userId, CreateOrderRequest request, string correlationId, CancellationToken ct = default)
    {
        EnsureEnabled();

        var key = request.IdempotencyKey?.Trim() ?? string.Empty;
        if (key.Length is < 8 or > 100)
            throw new ValidationException(nameof(request.IdempotencyKey), "An idempotency key of 8-100 characters is required.", "PAYMENT_IDEMPOTENCY_KEY_INVALID");

        var now = _clock.GetUtcNow().UtcDateTime;

        // A repeated request returns the order it already created; a key reused for different content is refused.
        var existing = await _store.GetOrderByIdempotencyKeyAsync(userId, key, ct);
        if (existing is not null)
        {
            EnsureSameRequest(existing, request);
            return await ResumeAsync(existing, correlationId, ct);
        }

        var priced = await _pricing.QuoteAsync(userId, new QuoteRequest(
            request.ProductType, request.PlanTier, request.PropertyId, request.Interval, request.CurrencyCode, request.BillingCountry), ct);

        var usable = await _providers.FindUsableAsync(request.ProviderCode ?? string.Empty, priced.CurrencyCode, priced.BillingCountry, ct)
            ?? throw new ValidationException(nameof(request.ProviderCode), "This payment method is not available for this currency or country.", "PAYMENT_PROVIDER_UNAVAILABLE_FOR_REQUEST");

        // Business-level idempotency for listing fees: one open order per listing and product.
        if (priced.PropertyId is { } listingId)
        {
            var open = await FindOpenFeeOrderAsync(userId, priced.ProductType, listingId, now, ct);
            if (open is not null) return await ResumeAsync(open, correlationId, ct);
        }

        if (await _store.CountOpenOrdersAsync(userId, now, ct) >= MaxOpenOrdersPerUser)
            throw new ConflictException("Too many unfinished payments. Finish or cancel one first.", "PAYMENT_TOO_MANY_OPEN_ORDERS");

        // Renewal consent: only valid for a subscription, with a recorded acceptance of the current terms.
        var consent = request.RenewalConsent;
        var autoRenew = consent is { Accepted: true };
        if (autoRenew)
        {
            if (priced.ProductType != PaymentProductType.PlanSubscription)
                throw new ValidationException("RenewalConsent", "Only a subscription can renew automatically.", "PAYMENT_RENEWAL_NOT_APPLICABLE");
            if (!usable.Capabilities.RecurringPayments)
                throw new ValidationException("RenewalConsent", "This payment method cannot renew automatically.", "PAYMENT_RENEWAL_UNSUPPORTED");
            if (!string.Equals(consent!.TermsVersion, _options.Value.TermsVersion, StringComparison.Ordinal))
                throw new ValidationException("RenewalConsent", "The terms changed. Review and accept the current terms.", "PAYMENT_TERMS_VERSION_MISMATCH");
        }

        // A listing fee reuses the existing fee request: it checks every eligibility rule (owner, state, quota) and
        // keeps a single ledger row per fee that delivery later confirms.
        Guid? feeTransactionId = null;
        if (priced.ProductType == PaymentProductType.FeaturedListing)
            feeTransactionId = (await _sender.Send(new RequestFeaturedListingCommand(priced.PropertyId!.Value, userId), ct)).TransactionId;
        else if (priced.ProductType == PaymentProductType.ListingExtension)
            feeTransactionId = (await _sender.Send(new RequestListingExtensionCommand(priced.PropertyId!.Value, userId), ct)).TransactionId;

        var expiresAt = now.AddMinutes(Math.Clamp(_options.Value.OrderTtlMinutes, 10, 1440));

        var order = PaymentOrder.Create(
            userId, priced.ProductType, priced.ProductCode, priced.PlanId, priced.PropertyId, priced.Description,
            priced.Interval, priced.PeriodDays, priced.CurrencyCode, priced.UnitAmount, priced.DiscountAmount,
            priced.TaxRatePercent, priced.TaxAmount, priced.TotalAmount, priced.ExchangeRateToUsd, priced.PriceSource,
            key, correlationId, expiresAt, now,
            autoRenewRequested: autoRenew,
            consentAcceptedAt: autoRenew ? now : null,
            consentTermsVersion: autoRenew ? consent!.TermsVersion : null);

        if (feeTransactionId is { } fee) order.LinkFeeTransaction(fee, now);
        order.AttachProvider(usable.Provider.Code, now);

        var (saved, created) = await _store.InsertOrderAsync(order, ct);
        if (!created) return await ResumeAsync(saved, correlationId, ct);

        _audit.Write(PaymentActorType.Customer, userId, PaymentAuditActions.OrderCreated, saved.Id, null, null,
            new { saved.OrderNumber, saved.ProductType, saved.ProductCode, saved.CurrencyCode, saved.TotalAmount, provider = usable.Provider.Code, autoRenew }, correlationId);
        await _uow.SaveChangesAsync(ct);

        return await OpenCheckoutAsync(saved, usable.Provider, correlationId, ct);
    }

    public async Task<PaymentOrderDto> GetOrderAsync(Guid userId, Guid orderId, CancellationToken ct = default)
    {
        // Another user's order id looks exactly like an unknown one.
        var order = await _store.GetOrderForUserAsync(orderId, userId, ct)
            ?? throw new NotFoundException("Order was not found.");
        return await ToDtoAsync(order, ct);
    }

    public async Task<PagedResult<PaymentOrderDto>> GetMyOrdersAsync(Guid userId, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);
        var total = await _store.CountUserOrdersAsync(userId, ct);
        var rows = await _store.GetUserOrdersAsync(userId, (page - 1) * pageSize, pageSize, ct);
        var items = new List<PaymentOrderDto>(rows.Count);
        foreach (var row in rows) items.Add(await ToDtoAsync(row, ct));
        return new PagedResult<PaymentOrderDto>(items, total, page, pageSize);
    }

    public async Task<PaymentOrderDto> CancelOrderAsync(Guid userId, Guid orderId, CancellationToken ct = default)
    {
        var order = await _store.GetOrderForUserAsync(orderId, userId, ct)
            ?? throw new NotFoundException("Order was not found.");

        if (order.IsPaid)
            throw new ConflictException("This order is already paid. Request a refund instead.", "PAYMENT_ORDER_ALREADY_PAID");
        if (order.Status == PaymentOrderStatus.Cancelled) return await ToDtoAsync(order, ct);
        if (!order.IsOpen)
            throw new ConflictException("This order can no longer be cancelled.", "PAYMENT_ORDER_NOT_CANCELLABLE");

        var now = _clock.GetUtcNow().UtcDateTime;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(order.Id), ct);
            // Re-read under the lock: a success webhook may have just committed.
            var fresh = await _store.GetOrderAsync(order.Id, ct) ?? order;
            if (fresh.IsPaid)
            {
                await _uow.RollbackTransactionAsync(ct);
                throw new ConflictException("This order is already paid. Request a refund instead.", "PAYMENT_ORDER_ALREADY_PAID");
            }
            fresh.Cancel(now);
            _audit.Write(PaymentActorType.Customer, userId, PaymentAuditActions.OrderCancelled, fresh.Id, null, null, null, fresh.CorrelationId);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
            return await ToDtoAsync(fresh, ct);
        }
        catch (ConflictException) { throw; }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────
    private void EnsureEnabled()
    {
        if (!_options.Value.Enabled)
            throw new PaymentUnavailableException("Online payments are not available.", PaymentUnavailableException.Disabled);
    }

    private static void EnsureSameRequest(PaymentOrder existing, CreateOrderRequest request)
    {
        var sameProduct = string.Equals(existing.ProductType.ToString(), request.ProductType, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.ProductCode, request.PlanTier?.Trim().ToLowerInvariant(), StringComparison.OrdinalIgnoreCase)
            && existing.PropertyId == request.PropertyId
            && string.Equals(existing.CurrencyCode, request.CurrencyCode?.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.ProviderCode, request.ProviderCode?.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!sameProduct)
            throw new ConflictException("This idempotency key was already used for a different order.", "PAYMENT_IDEMPOTENCY_KEY_REUSED");
    }

    private async Task<PaymentOrder?> FindOpenFeeOrderAsync(Guid userId, PaymentProductType type, Guid propertyId, DateTime now, CancellationToken ct)
    {
        var mine = await _store.GetUserOrdersAsync(userId, 0, 50, ct);
        return mine.FirstOrDefault(o => o.ProductType == type && o.PropertyId == propertyId && o.IsOpen && o.ExpiresAt > now);
    }

    /// <summary>Returns an existing order; if it never got a checkout session (a crash between the two writes) opens one now.</summary>
    private async Task<PaymentOrderDto> ResumeAsync(PaymentOrder order, string correlationId, CancellationToken ct)
    {
        if (order.Status == PaymentOrderStatus.Created && order.ExpiresAt > _clock.GetUtcNow().UtcDateTime
            && order.ProviderCode is { } code && _registry.Find(code) is { } provider
            && await _store.GetChargeForOrderAsync(order.Id, ct) is null)
            return await OpenCheckoutAsync(order, provider, correlationId, ct);

        return await ToDtoAsync(order, ct);
    }

    private async Task<PaymentOrderDto> OpenCheckoutAsync(PaymentOrder order, IPaymentProvider provider, string correlationId, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var returnBase = _options.Value.ReturnBaseUrl.TrimEnd('/');
        var account = await _accounts.GetByIdAsync(order.UserId, ct);

        var result = await provider.CreateCheckoutSessionAsync(new CheckoutSessionRequest(
            order.Id, order.OrderNumber, order.Description, order.TotalAmount, order.CurrencyCode, correlationId,
            $"{returnBase}/payments/orders/{order.Id}?result=return",
            $"{returnBase}/payments/orders/{order.Id}?result=cancel",
            order.ExpiresAt, account?.CountryCode, order.AutoRenewRequested), ct);

        if (!result.Succeeded || result.Value is null)
        {
            // The provider could not even open a session: nothing was charged. Mark the order failed so the customer can retry.
            order.MarkFailed(result.ErrorCode ?? "provider_unavailable", now);
            _audit.Write(PaymentActorType.System, null, PaymentAuditActions.OrderProviderFailed, order.Id, null, null,
                new { provider = provider.Code, code = result.ErrorCode, transient = result.IsTransient }, correlationId);
            await _uow.SaveChangesAsync(ct);
            _logger.LogWarning("Payment provider {Provider} could not open a checkout. OrderId={OrderId}, Code={Code}", provider.Code, order.Id, result.ErrorCode);
            throw new PaymentUnavailableException("The payment provider is unavailable. Nothing was charged. Please try again later.", PaymentUnavailableException.ProviderUnavailable);
        }

        var session = result.Value;
        _store.AddTransaction(PaymentTransaction.Open(order.Id, PaymentTransactionKind.Charge, provider.Code,
            session.ProviderReference, order.TotalAmount, order.CurrencyCode, session.CheckoutUrl, now));
        order.MarkPending(now);
        _audit.Write(PaymentActorType.System, null, PaymentAuditActions.OrderCheckoutOpened, order.Id, null, null,
            new { provider = provider.Code, providerReference = session.ProviderReference }, correlationId);
        await _uow.SaveChangesAsync(ct);

        return await ToDtoAsync(order, ct);
    }

    public async Task<PaymentOrderDto> ToDtoAsync(PaymentOrder order, CancellationToken ct = default)
    {
        var entitlement = await _store.GetEntitlementForOrderAsync(order.Id, ct);
        var invoice = order.IsPaid ? await _store.GetInvoiceForOrderAsync(order.Id, ct) : null;
        var charge = await _store.GetChargeForOrderAsync(order.Id, ct);
        var now = _clock.GetUtcNow().UtcDateTime;
        var provider = order.ProviderCode is null ? null : _registry.Find(order.ProviderCode);
        var checkoutUrl = order.IsOpen && order.ExpiresAt > now ? charge?.CheckoutUrl : null;
        var windowOpen = order.IsPaid && order.PaidAt is { } paid && now <= paid.AddDays(_options.Value.RefundRequestWindowDays);

        return new PaymentOrderDto(
            order.Id, order.OrderNumber, order.Status.ToString(), order.ProductType.ToString(), order.ProductCode, order.PropertyId,
            order.Description, order.BillingInterval.ToString(), order.CurrencyCode, order.UnitAmount, order.DiscountAmount,
            order.TaxRatePercent, order.TaxAmount, order.TotalAmount, order.RefundedAmount, order.ProviderCode, checkoutUrl,
            order.CreatedAt, order.ExpiresAt, order.PaidAt, order.FailureCode, entitlement?.Status.ToString(), entitlement?.FailureReason,
            order.IsRenewal, invoice?.Id, order.IsOpen && !order.IsPaid,
            windowOpen && order.RefundableAmount > 0 && order.Status is PaymentOrderStatus.Succeeded or PaymentOrderStatus.PartiallyRefunded,
            provider?.Environment == PaymentEnvironment.Sandbox);
    }
}

/// <summary>Advisory-lock keys for the payment engine (distinct from every other lock in the system).</summary>
public static class PaymentLocks
{
    private const long Base = 0x5041_0000_0000_0000L; // "PA" prefix keeps these away from the plain-int keys used elsewhere

    public static long ForOrder(Guid orderId) => Base | (long)(Hash(orderId) & 0x0000_FFFF_FFFF_FFFFUL);

    public static long ForSubscriptionUser(Guid userId) => Base | 0x0001_0000_0000_0000L | (long)(Hash(userId) & 0x0000_FFFF_FFFFUL);

    private static ulong Hash(Guid id)
    {
        var bytes = id.ToByteArray();
        var h = 14695981039346656037UL;
        foreach (var b in bytes) { h ^= b; h *= 1099511628211UL; }
        return h;
    }
}
