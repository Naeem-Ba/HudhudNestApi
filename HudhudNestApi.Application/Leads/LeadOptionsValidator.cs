using Microsoft.Extensions.Options;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// Refuses to start the host with an unusable "Leads" section, so a typo in configuration is a clear start-up failure and not a
/// request that is silently never escalated (or escalated every minute).
/// </summary>
public sealed class LeadOptionsValidator : IValidateOptions<LeadOptions>
{
    public ValidateOptionsResult Validate(string? name, LeadOptions o)
    {
        var errors = new List<string>();
        void Range(string key, int value, int min, int max)
        {
            if (value < min || value > max) errors.Add($"Leads:{key} must be between {min} and {max} (was {value}).");
        }

        Range(nameof(o.MaxOfficesPerLead), o.MaxOfficesPerLead, 1, 20);
        Range(nameof(o.EscalateAfterHours), o.EscalateAfterHours, 1, 24 * 14);
        Range(nameof(o.UnhandledAfterWorkingDays), o.UnhandledAfterWorkingDays, 1, 30);
        Range(nameof(o.ResponseTargetWorkingDays), o.ResponseTargetWorkingDays, 1, 60);
        Range(nameof(o.MaxEscalationRounds), o.MaxEscalationRounds, 0, 10);
        Range(nameof(o.MaxOfficesPerLeadTotal), o.MaxOfficesPerLeadTotal, 1, 50);
        Range(nameof(o.GracePeriodDays), o.GracePeriodDays, 1, 60);
        Range(nameof(o.FallbackUtcOffsetHours), o.FallbackUtcOffsetHours, -12, 14);
        Range(nameof(o.EscalationBatchSize), o.EscalationBatchSize, 1, 500);
        Range(nameof(o.EscalationHorizonDays), o.EscalationHorizonDays, 7, 730);
        Range(nameof(o.MaxNotifyRecipientsPerOffice), o.MaxNotifyRecipientsPerOffice, 1, 100);
        Range(nameof(o.NoticeRepairHours), o.NoticeRepairHours, 1, 24 * 7);
        Range(nameof(o.MaxCustomerNoticeAttempts), o.MaxCustomerNoticeAttempts, 1, 10);

        if (o.MaxOfficesPerLeadTotal < o.MaxOfficesPerLead)
            errors.Add("Leads:MaxOfficesPerLeadTotal cannot be lower than Leads:MaxOfficesPerLead.");
        if (o.ResponseTargetWorkingDays < o.UnhandledAfterWorkingDays)
            errors.Add("Leads:ResponseTargetWorkingDays cannot be lower than Leads:UnhandledAfterWorkingDays.");
        if (o.WorkingDays is null || o.WorkingDays.Count == 0 || o.WorkingDays.Distinct().Count() != o.WorkingDays.Count)
            errors.Add("Leads:WorkingDays needs at least one day and no repeats.");
        if (string.IsNullOrWhiteSpace(o.TimeZoneId))
            errors.Add("Leads:TimeZoneId is required.");

        if (o.TrackingKeys is { Count: > 0 })
        {
            foreach (var (version, key) in o.TrackingKeys)
            {
                if (version < 1) errors.Add("Leads:TrackingKeys versions start at 1.");
                if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
                    errors.Add($"Leads:TrackingKeys:{version} must be at least 32 characters.");
            }
            if (!o.TrackingKeys.ContainsKey(o.ActiveTrackingKeyVersion))
                errors.Add("Leads:ActiveTrackingKeyVersion must name one of Leads:TrackingKeys.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
