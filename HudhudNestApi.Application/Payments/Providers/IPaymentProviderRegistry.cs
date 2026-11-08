namespace HudhudNestApi.Application.Payments.Providers;

/// <summary>Finds adapters by code and applies the environment rules (the test provider is refused in Production).</summary>
public interface IPaymentProviderRegistry
{
    /// <summary>All adapters known to this deployment, usable or not (for the administrator's overview).</summary>
    IReadOnlyList<IPaymentProvider> All { get; }

    /// <summary>The adapter for a code, or null when unknown or not allowed in this environment.</summary>
    IPaymentProvider? Find(string code);

    /// <summary>True when the adapter may exist in this environment at all (the test provider never does in Production).</summary>
    bool IsAllowedHere(IPaymentProvider provider);
}
