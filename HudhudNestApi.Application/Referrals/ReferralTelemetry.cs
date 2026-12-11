using System.Diagnostics;
using System.Diagnostics.Metrics;
using HudhudNestApi.Application.Common.Observability;
using Microsoft.Extensions.Logging;

namespace HudhudNestApi.Application.Referrals;

/// <summary>
/// P3-01: one place for the referral journey's structured events and metrics, so a stalled referral can be
/// located by stage instead of guessed at. Every event carries a correlation id (the client's journey id when
/// the sign-up sent one, else the request trace id). Only ids and the normalised invitation code are logged:
/// never e-mail, phone, password, OTP or tokens, and never raw user input.
/// Event names: ReferralAttachAttempted, ReferralCreated, ReferralAttachSkipped, ReferralAttachFailed,
/// ReferralQualified, ReferralRejected, ReferralWaitingForCap, RewardRecorded. (ReferralCodeCaptured happens in the
/// browser and is counted there.)
/// </summary>
public static class ReferralTelemetry
{
    private static readonly Counter<long> AttachCounter =
        ApplicationTelemetry.Meter.CreateCounter<long>(
            "referral.attach",
            unit: "{attempt}",
            description: "Outcome of linking a new account to an invitation code at sign-up (tags: outcome, method).");

    private static readonly Counter<long> LifecycleCounter =
        ApplicationTelemetry.Meter.CreateCounter<long>(
            "referral.lifecycle",
            unit: "{event}",
            description: "Referral lifecycle events (tags: event).");

    public static string Correlation(string? journeyId) =>
        journeyId ?? Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

    public static void AttachAttempted(ILogger logger, Guid userId, string? code, string method, string correlationId, bool retry) =>
        logger.LogInformation(new EventId(7101, "ReferralAttachAttempted"),
            "ReferralAttachAttempted User={UserId} Code={Code} Method={Method} Retry={Retry} CorrelationId={CorrelationId}",
            userId, code, method, retry, correlationId);

    public static void Created(ILogger logger, Guid referralId, Guid referrerId, Guid referredId, string? code, string method, string correlationId)
    {
        AttachCounter.Add(1, new KeyValuePair<string, object?>("outcome", "created"), new KeyValuePair<string, object?>("method", method));
        logger.LogInformation(new EventId(7102, "ReferralCreated"),
            "ReferralCreated Referral={ReferralId} Referrer={ReferrerId} Referred={ReferredId} Code={Code} Method={Method} CorrelationId={CorrelationId}",
            referralId, referrerId, referredId, code, method, correlationId);
    }

    public static void Skipped(ILogger logger, Guid userId, ReferralAttachOutcome outcome, string? code, string method, string correlationId)
    {
        AttachCounter.Add(1, new KeyValuePair<string, object?>("outcome", outcome.ToString().ToLowerInvariant()), new KeyValuePair<string, object?>("method", method));
        logger.LogInformation(new EventId(7103, "ReferralAttachSkipped"),
            "ReferralAttachSkipped User={UserId} Reason={Reason} Code={Code} Method={Method} CorrelationId={CorrelationId}",
            userId, outcome, code, method, correlationId);
    }

    public static void Failed(ILogger logger, Exception ex, Guid userId, string? code, string method, string correlationId, bool retry)
    {
        AttachCounter.Add(1, new KeyValuePair<string, object?>("outcome", "failed"), new KeyValuePair<string, object?>("method", method));
        logger.LogError(new EventId(7104, "ReferralAttachFailed"), ex,
            "ReferralAttachFailed User={UserId} Code={Code} Method={Method} Retry={Retry} ErrorType={ErrorType} CorrelationId={CorrelationId}",
            userId, code, method, retry, ex.GetType().Name, correlationId);
    }

    public static void Qualified(ILogger logger, Guid referralId, Guid referrerId, Guid referredId)
    {
        LifecycleCounter.Add(1, new KeyValuePair<string, object?>("event", "qualified"));
        logger.LogInformation(new EventId(7105, "ReferralQualified"),
            "ReferralQualified Referral={ReferralId} Referrer={ReferrerId} Referred={ReferredId}", referralId, referrerId, referredId);
    }

    public static void Rejected(ILogger logger, Guid referralId, Guid referrerId, Guid referredId, string reason)
    {
        LifecycleCounter.Add(1, new KeyValuePair<string, object?>("event", "rejected"));
        logger.LogInformation(new EventId(7106, "ReferralRejected"),
            "ReferralRejected Referral={ReferralId} Referrer={ReferrerId} Referred={ReferredId} Reason={Reason}", referralId, referrerId, referredId, reason);
    }

    public static void WaitingForCap(ILogger logger, Guid referrerId, int waiting)
    {
        LifecycleCounter.Add(waiting, new KeyValuePair<string, object?>("event", "waiting_for_cap"));
        logger.LogInformation(new EventId(7107, "ReferralWaitingForCap"),
            "ReferralWaitingForCap Referrer={ReferrerId} Waiting={Waiting}", referrerId, waiting);
    }

    public static void RewardRecorded(ILogger logger, Guid referralId, Guid referrerId, Guid referredId)
    {
        LifecycleCounter.Add(1, new KeyValuePair<string, object?>("event", "reward_recorded"));
        logger.LogInformation(new EventId(7108, "RewardRecorded"),
            "RewardRecorded Referral={ReferralId} Referrer={ReferrerId} Referred={ReferredId}", referralId, referrerId, referredId);
    }
}
