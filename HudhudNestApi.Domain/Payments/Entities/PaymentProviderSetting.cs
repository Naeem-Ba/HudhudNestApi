using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// Administrator-controlled switch for one payment provider. It holds NO credentials: API keys and webhook
/// secrets live only in environment configuration (Payments:Providers:{code}:*). This row decides whether a
/// provider whose adapter is implemented may be offered to customers, for which currencies and countries.
/// </summary>
public sealed class PaymentProviderSetting : BaseEntity
{
    private PaymentProviderSetting() { }

    public string Code { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public PaymentEnvironment Environment { get; private set; }
    public bool IsEnabled { get; private set; }

    /// <summary>Currencies offered through this provider; empty means "whatever the adapter declares".</summary>
    public string[] Currencies { get; private set; } = [];

    /// <summary>Billing countries (ISO 3166-1 alpha-2) offered this provider; empty means all.</summary>
    public string[] Countries { get; private set; } = [];

    /// <summary>Evidence the owner recorded that the provider was cleared legally/commercially (free text, reference only).</summary>
    public string? BusinessApprovalNote { get; private set; }
    public DateTime? BusinessApprovedAt { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }

    public static PaymentProviderSetting Create(string code, string displayName, PaymentEnvironment environment, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new DomainException("Provider code is required.");
        return new PaymentProviderSetting
        {
            Code = code.Trim().ToLowerInvariant(),
            DisplayName = displayName,
            Environment = environment,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public void Configure(bool isEnabled, string[] currencies, string[] countries, string? approvalNote, Guid? adminUserId, DateTime utcNow)
    {
        IsEnabled = isEnabled;
        Currencies = currencies.Select(c => c.Trim().ToUpperInvariant()).Where(c => c.Length == 3).Distinct().ToArray();
        Countries = countries.Select(c => c.Trim().ToUpperInvariant()).Where(c => c.Length == 2).Distinct().ToArray();
        if (!string.IsNullOrWhiteSpace(approvalNote))
        {
            BusinessApprovalNote = approvalNote.Trim().Length > 500 ? approvalNote.Trim()[..500] : approvalNote.Trim();
            BusinessApprovedAt = utcNow;
        }
        UpdatedByUserId = adminUserId;
        UpdatedAt = utcNow;
    }
}
