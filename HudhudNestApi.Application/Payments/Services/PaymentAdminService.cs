using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

/// <summary>
/// What a finance administrator can DO (reading lists goes through IPaymentAdminQueries). There is deliberately no
/// "mark as paid" here: the only way an order becomes paid is a provider answer (webhook or status query).
/// An administrator can look, annotate, re-ask the provider, re-run a stored event, decide refunds and configure
/// which providers are offered. Every action is audited.
/// </summary>
public interface IPaymentAdminService
{
    Task<AdminOrderDetailDto> GetOrderDetailAsync(Guid orderId, CancellationToken ct = default);
    Task AddNoteAsync(Guid adminId, Guid orderId, string note, CancellationToken ct = default);

    /// <summary>Asks the provider for the real status of this order and applies it.</summary>
    Task<ReconcileOutcome> ResyncOrderAsync(Guid adminId, Guid orderId, CancellationToken ct = default);

    Task<ReconciliationResultDto> RunReconciliationAsync(Guid adminId, CancellationToken ct = default);
    Task ReprocessWebhookAsync(Guid adminId, Guid eventId, CancellationToken ct = default);

    Task<IReadOnlyList<AdminProviderDto>> GetProvidersAsync(CancellationToken ct = default);
    Task<AdminProviderDto> UpdateProviderAsync(Guid adminId, string code, UpdateProviderRequest request, CancellationToken ct = default);
}

public sealed class PaymentAdminService : IPaymentAdminService
{
    private const int MaxNoteLength = 1000;

    private readonly IPaymentStore _store;
    private readonly IPaymentAdminQueries _queries;
    private readonly IPaymentOrderService _orders;
    private readonly IPaymentLifecycleService _lifecycle;
    private readonly IPaymentWebhookProcessor _webhooks;
    private readonly IPaymentProviderCatalog _providers;
    private readonly IPaymentProviderRegistry _registry;
    private readonly IUnitOfWork _uow;
    private readonly PaymentAuditWriter _audit;
    private readonly TimeProvider _clock;

    public PaymentAdminService(
        IPaymentStore store, IPaymentAdminQueries queries, IPaymentOrderService orders, IPaymentLifecycleService lifecycle,
        IPaymentWebhookProcessor webhooks, IPaymentProviderCatalog providers, IPaymentProviderRegistry registry,
        IUnitOfWork uow, PaymentAuditWriter audit, TimeProvider clock)
    {
        _store = store; _queries = queries; _orders = orders; _lifecycle = lifecycle; _webhooks = webhooks;
        _providers = providers; _registry = registry; _uow = uow; _audit = audit; _clock = clock;
    }

    public async Task<AdminOrderDetailDto> GetOrderDetailAsync(Guid orderId, CancellationToken ct = default)
    {
        var order = await _store.GetOrderAsync(orderId, ct) ?? throw new NotFoundException("Order not found.");
        var dto = await _orders.ToDtoAsync(order, ct);

        var transactions = (await _store.GetTransactionsForOrderAsync(orderId, ct))
            .Select(t => new AdminTransactionDto(
                t.Id, t.Kind.ToString(), t.ProviderCode, t.ProviderReference, t.ProviderPaymentId, t.Amount, t.CurrencyCode,
                t.Status.ToString(), t.RawStatus, t.FailureCode, t.CreatedAt, t.SettledAt))
            .ToList();

        var refunds = (await _store.GetRefundsForOrderAsync(orderId, ct))
            .Select(r => new PaymentRefundDto(
                r.Id, r.OrderId, order.OrderNumber, r.Amount, r.CurrencyCode, r.Status.ToString(), r.Source.ToString(),
                r.Reason, r.DecisionNote, r.FailureReason, r.CreatedAt, r.ProcessedAt))
            .ToList();

        var audit = await _queries.GetAuditAsync(orderId, 1, 200, ct);
        var webhooks = await _queries.GetWebhooksAsync(null, orderId, 1, 100, ct);
        var userName = await _queries.GetUserNameAsync(order.UserId, ct);

        return new AdminOrderDetailDto(dto, order.UserId, userName, order.CorrelationId, transactions, refunds, audit.Items, webhooks.Items);
    }

    public async Task AddNoteAsync(Guid adminId, Guid orderId, string note, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(note)) throw new Common.Exceptions.ValidationException([new FluentValidation.Results.ValidationFailure("note", "A note is required.")]);
        var order = await _store.GetOrderAsync(orderId, ct) ?? throw new NotFoundException("Order not found.");
        var text = note.Trim();
        if (text.Length > MaxNoteLength) text = text[..MaxNoteLength];

        _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.ManualReviewNote, order.Id, null, null, new { note = text }, order.CorrelationId);
        await _uow.SaveChangesAsync(ct);
    }

    public async Task<ReconcileOutcome> ResyncOrderAsync(Guid adminId, Guid orderId, CancellationToken ct = default)
    {
        var order = await _store.GetOrderAsync(orderId, ct) ?? throw new NotFoundException("Order not found.");
        _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.ReconciliationChecked, order.Id, null, null, new { trigger = "admin_resync" }, order.CorrelationId);
        await _uow.SaveChangesAsync(ct);
        return await _lifecycle.ReconcileOrderAsync(orderId, ct);
    }

    public async Task<ReconciliationResultDto> RunReconciliationAsync(Guid adminId, CancellationToken ct = default)
    {
        _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.ReconciliationChecked, null, null, null, new { trigger = "admin_batch" });
        await _uow.SaveChangesAsync(ct);
        return await _lifecycle.ReconcileOrdersAsync(100, ct);
    }

    public Task ReprocessWebhookAsync(Guid adminId, Guid eventId, CancellationToken ct = default)
        => _webhooks.ScheduleReprocessAsync(eventId, adminId, ct);

    public Task<IReadOnlyList<AdminProviderDto>> GetProvidersAsync(CancellationToken ct = default)
        => _providers.GetAdminOverviewAsync(ct);

    public async Task<AdminProviderDto> UpdateProviderAsync(Guid adminId, string code, UpdateProviderRequest request, CancellationToken ct = default)
    {
        var provider = _registry.All.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase))
                       ?? throw new NotFoundException("Unknown payment provider.");
        var caps = await provider.GetCapabilitiesAsync(ct);

        if (request.IsEnabled)
        {
            if (!caps.IsImplemented)
                throw new ConflictException("This provider's adapter is not implemented yet, so it cannot be enabled.");
            if (!_registry.IsAllowedHere(provider))
                throw new ConflictException("This provider is not allowed in this environment.");
        }

        var existing = await _store.GetProviderSettingAsync(provider.Code, ct);
        var now = _clock.GetUtcNow().UtcDateTime;

        // A real provider cannot be switched on without a recorded business/legal approval. The sandbox provider needs none.
        var hasApproval = !string.IsNullOrWhiteSpace(request.BusinessApprovalNote) || existing?.BusinessApprovedAt is not null;
        if (request.IsEnabled && provider.Environment == PaymentEnvironment.Production && !hasApproval)
            throw new ConflictException("A real payment provider needs a recorded business approval note before it can be enabled.");

        var setting = existing;
        if (setting is null)
        {
            setting = PaymentProviderSetting.Create(provider.Code, provider.DisplayName, provider.Environment, now);
            _store.AddProviderSetting(setting);
        }

        var wasEnabled = setting.IsEnabled;
        setting.Configure(
            request.IsEnabled,
            request.Currencies?.ToArray() ?? setting.Currencies,
            request.Countries?.ToArray() ?? setting.Countries,
            request.BusinessApprovalNote, adminId, now);

        _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.ProviderConfigured, null, null, null,
            new { provider = provider.Code, enabledBefore = wasEnabled, enabledAfter = request.IsEnabled, currencies = setting.Currencies, countries = setting.Countries });
        await _uow.SaveChangesAsync(ct);

        return (await _providers.GetAdminOverviewAsync(ct)).First(p => string.Equals(p.Code, provider.Code, StringComparison.OrdinalIgnoreCase));
    }
}
