namespace HudhudNestApi.Infrastructure.Payments;

/// <summary>One counter of the gapless invoice / credit-note numbering ("invoice-2026"). Persistence detail, not a domain concept.</summary>
public sealed class PaymentNumberCounter
{
    public string Key { get; set; } = string.Empty;
    public long LastValue { get; set; }
}
