using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace HudhudNestApi.Application.Common.Observability;

public static class ApplicationTelemetry
{
    public const string ActivitySourceName = "HudhudNestApi.Application";
    public const string MeterName = "HudhudNestApi.Application";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName, "1.0.0");
    public static readonly Meter Meter = new(MeterName, "1.0.0");

    private static readonly Counter<long> RequestCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.application.requests",
            unit: "requests",
            description: "Application requests grouped by request kind and outcome.");

    private static readonly Histogram<double> RequestDuration =
        Meter.CreateHistogram<double>(
            "hudhudnest.application.request.duration",
            unit: "ms",
            description: "Application request duration in milliseconds.");

    private static readonly IReadOnlyDictionary<string, Counter<long>> AuthenticationCounters =
        new Dictionary<string, Counter<long>>(StringComparer.Ordinal)
        {
            ["account_resolution"] = Meter.CreateCounter<long>("auth.account_resolution"),
            ["account_creation"] = Meter.CreateCounter<long>("auth.account_creation"),
            ["account_linking"] = Meter.CreateCounter<long>("auth.account_linking"),
            ["phone_verification"] = Meter.CreateCounter<long>("auth.phone_verification"),
            ["session_issuance"] = Meter.CreateCounter<long>("auth.session_issuance"),
            ["compensation"] = Meter.CreateCounter<long>("auth.compensation"),
            ["concurrency_conflict"] = Meter.CreateCounter<long>("auth.concurrency_conflict")
        };

    public static void RecordRequest(
        string requestKind,
        string outcome,
        double elapsedMilliseconds)
    {
        var tags = new KeyValuePair<string, object?>[]
        {
            new("request_kind", requestKind),
            new("outcome", outcome)
        };

        RequestCounter.Add(1, tags);
        RequestDuration.Record(elapsedMilliseconds, tags);
    }

    public static void RecordAuthenticationStage(
        string stage,
        string outcome,
        string method)
    {
        if (!AuthenticationCounters.TryGetValue(stage, out var counter))
        {
            throw new ArgumentOutOfRangeException(nameof(stage));
        }

        counter.Add(
            1,
            new KeyValuePair<string, object?>("outcome", outcome),
            new KeyValuePair<string, object?>("authentication_method", method));
    }

    private static readonly Counter<long> OtpSendCounter =
        Meter.CreateCounter<long>(
            "auth.otp.send",
            description:
                "Phone OTP sends by channel and outcome (sent, unreachable, provider_unavailable, " +
                "channel_unavailable, rate_limited, daily_cap, country_rejected). Never labelled with a phone number. " +
                "No unit on purpose: the Prometheus series is exactly auth_otp_send_total (alert rules rely on it).");

    private static readonly Counter<long> OtpVerificationCounter =
        Meter.CreateCounter<long>(
            "auth.otp.verification",
            unit: "verifications",
            description: "Phone OTP verification attempts by channel and outcome (succeeded, failed).");

    /// <summary>Channel and outcome are small fixed sets, so the label cardinality stays bounded.</summary>
    public static void RecordOtpSend(string channel, string outcome)
        => OtpSendCounter.Add(
            1,
            new KeyValuePair<string, object?>("channel", channel),
            new KeyValuePair<string, object?>("outcome", outcome));

    public static void RecordOtpVerification(string channel, string outcome)
        => OtpVerificationCounter.Add(
            1,
            new KeyValuePair<string, object?>("channel", channel),
            new KeyValuePair<string, object?>("outcome", outcome));

    private static readonly Counter<long> SocialPublicationAttemptCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.social.publication.attempts",
            description:
                "Finished social publish attempts by platform and outcome (published, retrying, failed). " +
                "A non-published outcome also carries failure_reason_category = the SocialPublicationErrorCode " +
                "name (a fixed enum). Never labelled with an account, property or publication id.");

    /// <summary>Platform and failure_reason_category are fixed enum names and outcome is one of three values, so the label cardinality stays bounded.</summary>
    public static void RecordSocialPublicationAttempt(string platform, string outcome, string? failureReasonCategory)
    {
        if (failureReasonCategory is null)
        {
            SocialPublicationAttemptCounter.Add(
                1,
                new KeyValuePair<string, object?>("platform", platform),
                new KeyValuePair<string, object?>("outcome", outcome));
            return;
        }

        SocialPublicationAttemptCounter.Add(
            1,
            new KeyValuePair<string, object?>("platform", platform),
            new KeyValuePair<string, object?>("outcome", outcome),
            new KeyValuePair<string, object?>("failure_reason_category", failureReasonCategory));
    }

    private static readonly Counter<long> BreachScreeningCounter =
        Meter.CreateCounter<long>(
            "auth.password_breach_screening",
            description:
                "Password breach-screening attempts by outcome. Screening fails open, so " +
                "'unavailable' and 'circuit_open' mean passwords were accepted without " +
                "being checked -- alert on those rather than reading silence as safety.");

    /// <summary>
    /// Outcome is one of: clean, breached, unavailable, circuit_open.
    /// </summary>
    public static void RecordPasswordBreachScreening(string outcome)
        => BreachScreeningCounter.Add(
            1,
            new KeyValuePair<string, object?>("outcome", outcome));

    private static readonly Counter<long> EmailSendCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.email.send",
            description:
                "Outgoing email sends by outcome (sent, failed). Never labelled with an address. " +
                "Prometheus series: hudhudnest_email_send_total.");

    /// <summary>Outcome is "sent" or "failed", so the label cardinality stays bounded.</summary>
    public static void RecordEmailSend(string outcome)
        => EmailSendCounter.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    private static readonly Counter<long> RateLimiterFailClosedCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.rate_limiter.fail_closed",
            description:
                "Requests refused with 503 because Redis could not count them and the policy fails closed " +
                "(sign-in, OTP). Prometheus series: hudhudnest_rate_limiter_fail_closed_total.");

    public static void RecordRateLimiterFailClosed()
        => RateLimiterFailClosedCounter.Add(1);

    private static readonly Counter<long> RedisFeatureDegradedCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.redis.feature_degraded",
            description:
                "Requests served on a degraded path because Redis was unavailable, by feature " +
                "(rate_limit_fallback). Prometheus series: hudhudnest_redis_feature_degraded_total.");

    /// <summary>Feature is a short fixed name, never a key or a user value.</summary>
    public static void RecordRedisFeatureDegraded(string feature)
        => RedisFeatureDegradedCounter.Add(1, new KeyValuePair<string, object?>("feature", feature));
}
