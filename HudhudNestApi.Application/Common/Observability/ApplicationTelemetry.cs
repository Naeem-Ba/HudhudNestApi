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

    /// <summary>Kinds an error report from a client may carry. Anything else is counted as "other".</summary>
    public static readonly IReadOnlySet<string> ClientErrorKinds =
        new HashSet<string>(StringComparer.Ordinal) { "js", "promise", "render", "chunk", "http", "native", "other" };

    /// <summary>Client platforms we tell apart. Anything else is counted as "unknown".</summary>
    public static readonly IReadOnlySet<string> ClientPlatforms =
        new HashSet<string>(StringComparer.Ordinal) { "web", "android", "ios", "unknown" };

    private static readonly Counter<long> ClientErrorCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.client.errors",
            description:
                "Unhandled errors reported by the web and mobile app, by kind and platform. No user, address, URL " +
                "or message text is ever a label. Prometheus series: hudhudnest_client_errors_total.");

    /// <summary>Both values are checked against fixed sets, so a client cannot widen the label space.</summary>
    public static void RecordClientError(string kind, string platform)
        => ClientErrorCounter.Add(
            1,
            new KeyValuePair<string, object?>("kind", ClientErrorKinds.Contains(kind) ? kind : "other"),
            new KeyValuePair<string, object?>("platform", ClientPlatforms.Contains(platform) ? platform : "unknown"));

    /// <summary>Product events counted without any identifier. The names are the only ones that may be recorded.</summary>
    public static class ProductEvents
    {
        public const string ListingSearch = "listing_search";
        public const string ListingShared = "listing_shared";

        public static readonly IReadOnlySet<string> All =
            new HashSet<string>(StringComparer.Ordinal) { ListingSearch, ListingShared };
    }

    private static readonly Counter<long> ProductEventCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.product.events",
            description:
                "Aggregate product events with no user, device or address attached (listing searches by kind, " +
                "listing shares by platform). Registrations, favourites, contacts and publications live in the growth " +
                "event log. Prometheus series: hudhudnest_product_events_total.");

    // ---------------------------------------------------------------- Public buy/rent requests (counts only, never contact data)

    private static readonly Counter<long> PublicLeadCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.public_lead.submitted",
            description:
                "Public buy/rent requests by kind (Buy, Rent) and outcome (distributed, unassigned, duplicate, trap). " +
                "Never labelled with a name, phone, address, reference or place. No unit on purpose: the Prometheus series is " +
                "exactly hudhudnest_public_lead_submitted_total.");

    private static readonly Counter<long> PublicLeadNotificationCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.public_lead.notification",
            description:
                "Notices about public requests by audience (office, admin) and outcome (sent, failed). The Prometheus series " +
                "is exactly hudhudnest_public_lead_notification_total.");

    private static readonly Counter<long> PublicLeadEscalationCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.public_lead.escalation",
            description:
                "Escalation steps taken by the lead job by stage (unviewed, unhandled, overdue, customer_notice, run) and outcome. " +
                "Counts only. The Prometheus series is exactly hudhudnest_public_lead_escalation_total.");

    public static void RecordPublicLeadEscalation(string stage, string outcome)
        => PublicLeadEscalationCounter.Add(
            1,
            new KeyValuePair<string, object?>("stage", stage),
            new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>Kind and outcome are fixed words, so the label cardinality stays bounded.</summary>
    public static void RecordPublicLead(string kind, string outcome)
        => PublicLeadCounter.Add(
            1,
            new KeyValuePair<string, object?>("kind", kind),
            new KeyValuePair<string, object?>("outcome", outcome));

    public static void RecordPublicLeadNotification(string audience, string outcome)
        => PublicLeadNotificationCounter.Add(
            1,
            new KeyValuePair<string, object?>("audience", audience),
            new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>Variant is a short fixed word (an enum name), never free text; unknown events are dropped.</summary>
    public static void RecordProductEvent(string eventName, string variant)
    {
        if (!ProductEvents.All.Contains(eventName)) return;
        ProductEventCounter.Add(
            1,
            new KeyValuePair<string, object?>("event", eventName),
            new KeyValuePair<string, object?>("variant", string.IsNullOrWhiteSpace(variant) ? "none" : variant));
    }

    // ---------------------------------------------------------------- Hudhud AI (counts and timings only, never text)

    private static readonly HashSet<string> AiIntentSources =
        new(StringComparer.Ordinal) { "Rules", "Model", "RulesAfterModelFailure" };

    private static readonly HashSet<string> AiModelOutcomes =
        new(StringComparer.Ordinal) { "Ok", "InvalidOutput", "Transient", "Permanent", "Overloaded", "Timeout", "Disabled" };

    private static readonly Counter<long> AiIntentCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.ai.intents",
            description: "Hudhud AI messages by what understood them (Rules, Model, RulesAfterModelFailure). No content, no user.");

    private static readonly Counter<long> AiModelCallCounter =
        Meter.CreateCounter<long>(
            "hudhudnest.ai.model.calls",
            description:
                "Calls to the self-hosted language model by outcome (Ok, InvalidOutput, Transient, Permanent, Overloaded, " +
                "Timeout, Disabled). Prometheus series: hudhudnest_ai_model_calls_total.");

    private static readonly Histogram<double> AiModelLatency =
        Meter.CreateHistogram<double>(
            "hudhudnest.ai.model.duration",
            unit: "ms",
            description: "Time of one language-model call, including the wait for a free slot.");

    private static readonly Counter<long> AiModelTokens =
        Meter.CreateCounter<long>(
            "hudhudnest.ai.model.tokens",
            description: "Tokens processed by the self-hosted model, by direction (input, output).");

    /// <summary>The source is checked against a fixed set, so the label space cannot grow.</summary>
    public static void RecordAiIntentSource(string source)
        => AiIntentCounter.Add(1, new KeyValuePair<string, object?>("source", AiIntentSources.Contains(source) ? source : "other"));

    public static void RecordAiModelCall(string outcome, double elapsedMilliseconds, HudhudNestApi.Application.Ai.Models.ChatUsage? usage)
    {
        var tag = new KeyValuePair<string, object?>("outcome", AiModelOutcomes.Contains(outcome) ? outcome : "other");
        AiModelCallCounter.Add(1, tag);
        AiModelLatency.Record(elapsedMilliseconds, tag);
        if (usage is null) return;
        AiModelTokens.Add(Math.Max(0, usage.InputTokens), new KeyValuePair<string, object?>("direction", "input"));
        AiModelTokens.Add(Math.Max(0, usage.OutputTokens), new KeyValuePair<string, object?>("direction", "output"));
    }
}
