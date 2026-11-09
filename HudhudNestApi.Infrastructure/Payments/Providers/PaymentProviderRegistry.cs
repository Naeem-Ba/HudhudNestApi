using Microsoft.Extensions.Hosting;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Infrastructure.Payments.Providers;

/// <summary>
/// Knows every adapter shipped in this build. The sandbox provider is part of the build but is refused in Production by
/// the environment name — independent of any setting an administrator could change in the database.
/// </summary>
public sealed class PaymentProviderRegistry : IPaymentProviderRegistry
{
    private readonly IReadOnlyList<IPaymentProvider> _all;
    private readonly bool _isProduction;

    public PaymentProviderRegistry(IEnumerable<IPaymentProvider> providers, IHostEnvironment environment)
    {
        _all = providers.OrderBy(p => p.Environment).ThenBy(p => p.Code, StringComparer.Ordinal).ToList();
        _isProduction = environment.IsProduction();
    }

    public IReadOnlyList<IPaymentProvider> All => _all;

    public IPaymentProvider? Find(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var provider = _all.FirstOrDefault(p => string.Equals(p.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));
        return provider is not null && IsAllowedHere(provider) ? provider : null;
    }

    public bool IsAllowedHere(IPaymentProvider provider)
        => !(_isProduction && provider.Environment == PaymentEnvironment.Sandbox);
}
