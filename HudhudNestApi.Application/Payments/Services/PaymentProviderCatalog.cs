using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

public sealed record UsableProvider(
    IPaymentProvider Provider,
    ProviderCapabilities Capabilities,
    IReadOnlyList<string> Currencies,
    IReadOnlyList<string> Countries);

public interface IPaymentProviderCatalog
{
    /// <summary>Providers a customer may be offered right now for a currency and (optional) country.</summary>
    Task<IReadOnlyList<UsableProvider>> GetUsableAsync(string? currencyCode, string? country, CancellationToken ct = default);

    Task<UsableProvider?> FindUsableAsync(string providerCode, string currencyCode, string? country, CancellationToken ct = default);

    Task<IReadOnlyList<AdminProviderDto>> GetAdminOverviewAsync(CancellationToken ct = default);
}

/// <summary>
/// Decides which adapters may be offered. A provider is usable only when ALL of these hold: the adapter really exists
/// (IsImplemented), it is allowed in this environment (the sandbox provider never is in Production), an administrator
/// enabled it, and — for a real provider — the owner recorded a business approval. Nothing is enabled by default.
/// </summary>
public sealed class PaymentProviderCatalog : IPaymentProviderCatalog
{
    private readonly IPaymentProviderRegistry _registry;
    private readonly IPaymentStore _store;
    private readonly IPaymentOptionsAccessor _options;

    public PaymentProviderCatalog(IPaymentProviderRegistry registry, IPaymentStore store, IPaymentOptionsAccessor options)
    {
        _registry = registry;
        _store = store;
        _options = options;
    }

    public async Task<IReadOnlyList<UsableProvider>> GetUsableAsync(string? currencyCode, string? country, CancellationToken ct = default)
    {
        var settings = (await _store.GetProviderSettingsAsync(ct)).ToDictionary(s => s.Code, StringComparer.OrdinalIgnoreCase);
        var result = new List<UsableProvider>();

        foreach (var provider in _registry.All)
        {
            var caps = await provider.GetCapabilitiesAsync(ct);
            settings.TryGetValue(provider.Code, out var setting);
            if (!IsUsable(provider, caps, setting)) continue;

            var currencies = EffectiveList(setting?.Currencies, caps.Currencies);
            var countries = setting?.Countries is { Length: > 0 } c ? c : [];

            if (!string.IsNullOrWhiteSpace(currencyCode) &&
                !currencies.Contains(currencyCode.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(country) && countries.Length > 0 &&
                !countries.Contains(country.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase))
                continue;

            result.Add(new UsableProvider(provider, caps, currencies, countries));
        }

        return result;
    }

    public async Task<UsableProvider?> FindUsableAsync(string providerCode, string currencyCode, string? country, CancellationToken ct = default)
        => (await GetUsableAsync(currencyCode, country, ct))
            .FirstOrDefault(u => string.Equals(u.Provider.Code, providerCode, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<AdminProviderDto>> GetAdminOverviewAsync(CancellationToken ct = default)
    {
        var settings = (await _store.GetProviderSettingsAsync(ct)).ToDictionary(s => s.Code, StringComparer.OrdinalIgnoreCase);
        var list = new List<AdminProviderDto>();
        foreach (var provider in _registry.All)
        {
            var caps = await provider.GetCapabilitiesAsync(ct);
            settings.TryGetValue(provider.Code, out var setting);
            list.Add(new AdminProviderDto(
                provider.Code, provider.DisplayName, provider.Environment.ToString(),
                caps.IsImplemented, _registry.IsAllowedHere(provider), IsUsable(provider, caps, setting),
                caps.HostedCheckout, caps.Cards, caps.Wallets, caps.QrCode, caps.Webhooks, caps.RecurringPayments, caps.Refunds,
                caps.Currencies, setting?.Currencies ?? [], setting?.Countries ?? [],
                setting?.BusinessApprovalNote, setting?.BusinessApprovedAt, caps.Notes));
        }
        return list;
    }

    private bool IsUsable(IPaymentProvider provider, ProviderCapabilities caps, PaymentProviderSetting? setting)
    {
        if (!_options.Value.Enabled || !caps.IsImplemented || !_registry.IsAllowedHere(provider)) return false;

        if (provider.Environment == PaymentEnvironment.Sandbox)
            return _options.Value.AllowTestProvider; // sandbox adapters need no approval, only the explicit non-production flag

        return setting is { IsEnabled: true, BusinessApprovedAt: not null };
    }

    private static IReadOnlyList<string> EffectiveList(string[]? configured, IReadOnlyList<string> adapter)
    {
        if (configured is { Length: > 0 })
            return adapter.Count == 0 ? configured : configured.Where(c => adapter.Contains(c, StringComparer.OrdinalIgnoreCase)).ToArray();
        return adapter;
    }
}
