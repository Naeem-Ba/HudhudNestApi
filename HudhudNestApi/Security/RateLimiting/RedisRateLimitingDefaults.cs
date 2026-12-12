namespace HudhudNestApi.Security.RateLimiting;

internal static class RedisRateLimitingDefaults
{
    public static IReadOnlyDictionary<string, RedisFixedWindowRateLimitPolicyOptions> Policies { get; }
        = new Dictionary<string, RedisFixedWindowRateLimitPolicyOptions>(StringComparer.OrdinalIgnoreCase)
        {
            ["send-otp"] = FailClosedPolicy(3, TimeSpan.FromMinutes(15)),
            ["verify-otp"] = FailClosedPolicy(5, TimeSpan.FromMinutes(15)),
            ["auth-password-reset"] = FailClosedPolicy(3, TimeSpan.FromHours(1)),
            // Own buckets so confirming/resending a confirmation link no longer drains the
            // forgot-password budget (see RateLimitingRegistration.cs).
            ["email-verify"] = FailClosedPolicy(20, TimeSpan.FromHours(1)),
            ["email-confirmation-resend"] = FailClosedPolicy(5, TimeSpan.FromHours(1)),
            ["contact"] = Policy(5, TimeSpan.FromHours(1)),
            // Landing-page waitlist / lead capture — same cadence as "contact".
            ["leads-submit"] = Policy(5, TimeSpan.FromHours(1)),
            // Buy/rent request from a visitor without an account (POST /api/public-leads). The handler adds per-client and
            // per-phone caps and a human check on repeats; this is the outer per-address bound.
            ["public-lead-submit"] = Policy(10, TimeSpan.FromHours(1)),
            // Following a request by reference number and tracking code, and answering about it. The code has 80 bits, so this limit
            // protects load and makes guessing pointless rather than carrying the security alone.
            ["public-lead-track"] = Policy(30, TimeSpan.FromMinutes(10)),
            // Newsletter double opt-in, confirmation and unsubscribe.
            ["newsletter-public"] = Policy(10, TimeSpan.FromHours(1)),
            // Landing-page willingness-to-pay survey — same cadence as "leads-submit".
            ["surveys-submit"] = Policy(5, TimeSpan.FromHours(1)),
            // Marketing conversion-funnel events — higher cadence, one visit fires several.
            ["marketing-events"] = Policy(60, TimeSpan.FromMinutes(1)),
            // Browser CSP violation reports (QA phase 17, P17-D05).
            ["csp-report"] = Policy(30, TimeSpan.FromMinutes(1)),
            // App error reports (QA phase 21, D07).
            ["client-telemetry"] = Policy(20, TimeSpan.FromMinutes(1)),
            ["auth-login"] = FailClosedPolicy(10, TimeSpan.FromMinutes(1)),
            ["auth-register"] = FailClosedPolicy(5, TimeSpan.FromMinutes(10)),
            // Refresh and logout fall back to a per-instance count like ordinary writes (owner's decision of
            // 2026-11-07): a refresh token is 256 random bits, so this limit bounds load, not guessing, and
            // failing it closed would sign every user out of a working app once the access token expires.
            ["auth-refresh"] = Policy(20, TimeSpan.FromMinutes(5)),
            ["auth-logout"] = Policy(20, TimeSpan.FromMinutes(5)),
            ["public-search"] = PublicReadPolicy(120, TimeSpan.FromMinutes(1)),
            ["geo-search"] = PublicReadPolicy(60, TimeSpan.FromMinutes(1)),
            // RELEASE-BLOCKERS-AR.md B-7: GET /api/agencies/{slug} was anonymous with no
            // limit at all. Same cadence as public-search — it is the same kind of
            // anonymous, browsable public page.
            ["agencies-public"] = PublicReadPolicy(120, TimeSpan.FromMinutes(1)),
            // RELEASE-BLOCKERS-AR.md B-7: shared policy for the remaining anonymous
            // read-only/reference endpoints that had no rate limit at all. Same cadence as
            // public-search/agencies-public.
            ["public-read"] = PublicReadPolicy(120, TimeSpan.FromMinutes(1)),
            // Automatic listing translation: one call per opened listing, and a miss can spend provider
            // quota, so tighter than a read. A stored translation costs one query, a miss one provider call.
            ["listing-translation"] = Policy(30, TimeSpan.FromMinutes(1)),
            // Titles of a page of results (home, search): same shape as the in-memory policy in RateLimitingRegistration.
            ["listing-title-translation"] = Policy(60, TimeSpan.FromMinutes(1)),
            // Hudhud AI: the stored daily/monthly quota is the real limit; these only stop bursts.
            ["ai-chat"] = Policy(10, TimeSpan.FromMinutes(1)),
            ["ai-read"] = Policy(60, TimeSpan.FromMinutes(1)),
            ["visits"] = Policy(10, TimeSpan.FromHours(1)),
            ["reviews"] = Policy(5, TimeSpan.FromHours(24)),
            // Reporting a service review has its own bucket: sharing "reviews" let five reports block the user's own ratings (and vice versa).
            ["service-review-reports"] = Policy(5, TimeSpan.FromHours(24)),
            ["service-requests"] = Policy(10, TimeSpan.FromHours(1)),
            ["service-request-documents"] = Policy(20, TimeSpan.FromHours(1)),
            // Messages inside a service request: a negotiation, not a chat room.
            ["service-messages"] = Policy(120, TimeSpan.FromHours(1)),
            // Listing reports — see RateLimitingRegistration's in-memory fallback policy.
            ["listing-reports"] = Policy(10, TimeSpan.FromHours(1)),
            // Joining the marketplace as a provider — same cadence as "contact", which it replaces.
            ["provider-applications"] = Policy(10, TimeSpan.FromHours(1)),
            // Short-Stay Accommodation — same cadence as visits/public-search respectively.
            ["shortstay-booking"] = Policy(10, TimeSpan.FromHours(1)),
            ["shortstay-search"] = PublicReadPolicy(120, TimeSpan.FromMinutes(1)),
            // Phase 5 (Account Deletion): same cadence as auth-password-reset — see
            // RateLimitingRegistration's in-memory fallback policy for the full rationale.
            ["account-delete"] = Policy(3, TimeSpan.FromHours(1)),
            // Finding F7: self-service data export — see RateLimitingRegistration's in-memory
            // fallback policy for the full rationale.
            ["data-export"] = Policy(1, TimeSpan.FromHours(24)),
            // Valuation Stage 7 — see RateLimitingRegistration's in-memory fallback policy for
            // the full rationale (same cadence as visits/service-requests).
            ["valuation-inquiries"] = Policy(10, TimeSpan.FromHours(1)),
            // Security audit 2026-10-03 (F-06, F-02) — see RateLimitingRegistration's in-memory
            // fallback policies for the full rationale.
            // Electronic payments — see RateLimitingRegistration's in-memory fallback policies for the rationale.
            ["payments-write"] = Policy(20, TimeSpan.FromMinutes(10)),
            ["payment-webhooks"] = PublicReadPolicy(300, TimeSpan.FromMinutes(1)),
            ["user-write"] = Policy(60, TimeSpan.FromMinutes(1)),
            // Security audit 2026-12-05, B-03: default for authenticated writes that name no policy (see DefaultWriteRateLimitConvention).
            ["default-write"] = Policy(120, TimeSpan.FromMinutes(1)),
            ["auth-password-change"] = FailClosedPolicy(5, TimeSpan.FromHours(1)),
            // Agency invite by e-mail/phone — see RateLimitingRegistration's in-memory fallback.
            ["agency-invite"] = Policy(20, TimeSpan.FromHours(1)),
            // Social Sharing / UTM attribution / Social Distribution — see
            // RateLimitingRegistration's in-memory fallback policies for the full rationale.
            // Without an entry here the Redis limiter answered these endpoints with 500
            // ("Rate limit policy is not configured") whenever Redis rate limiting was on.
            ["property-share-events"] = Policy(20, TimeSpan.FromMinutes(1)),
            ["property-attribution-events"] = Policy(40, TimeSpan.FromMinutes(1)),
            ["listing-views"] = Policy(30, TimeSpan.FromMinutes(1)),
            ["social-distribution-write"] = Policy(30, TimeSpan.FromMinutes(1)),
            // Location catalog: map lookups and proposals for new places (see RateLimitingRegistration).
            ["location-geocode"] = Policy(30, TimeSpan.FromMinutes(1)),
            ["location-requests"] = Policy(20, TimeSpan.FromHours(1))
        };

    /// <summary>
    /// Anonymous public read policies are counted in process memory (launch audit A6-002): on
    /// Redis every public GET cost at least one command, which exhausts the Upstash free quota
    /// and turns every public page into a 503 ("Rate limiter backend is unavailable").
    /// Login, OTP, reset and every write policy stay on Redis.
    /// </summary>
    private static RedisFixedWindowRateLimitPolicyOptions PublicReadPolicy(int permitLimit, TimeSpan window)
    {
        var policy = Policy(permitLimit, window);
        policy.InProcess = true;
        return policy;
    }

    /// <summary>
    /// Sign-in, OTP, registration, password reset/change and e-mail confirmation: when Redis cannot count the
    /// request the answer is 503, never "unlimited" (docs/operations/redis-failure-policy.md, security rules).
    /// </summary>
    private static RedisFixedWindowRateLimitPolicyOptions FailClosedPolicy(
        int permitLimit,
        TimeSpan window)
    {
        var policy = Policy(permitLimit, window);
        policy.FallbackWhenUnavailable = false;
        return policy;
    }

    /// <summary>
    /// Every other policy counts in process memory with the same limit while Redis is unavailable, so ordinary
    /// writes keep working through an outage (decision of 2026-11-07, option c of finding D15).
    /// </summary>
    private static RedisFixedWindowRateLimitPolicyOptions Policy(
        int permitLimit,
        TimeSpan window,
        int queueLimit = 0)
        => new()
        {
            PermitLimit = permitLimit,
            WindowSeconds = checked((int)window.TotalSeconds),
            QueueLimit = queueLimit,
            FallbackWhenUnavailable = true
        };
}
