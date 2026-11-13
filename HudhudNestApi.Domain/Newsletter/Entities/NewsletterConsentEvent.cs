using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Domain.Newsletter.Entities;

/// <summary>
/// One immutable fact about a <see cref="NewsletterSubscription"/>: who (the subscription), what (type), when (UTC),
/// through which surface (source) and action (method), against which privacy-policy version and in which language.
/// Rows are only ever added, never changed, so the proof of a past consent cannot drift (GDPR Art. 7(1)).
/// No IP address and no user agent are stored: they are not needed to prove the double opt-in.
/// </summary>
public sealed class NewsletterConsentEvent
{
    private NewsletterConsentEvent() { }

    public Guid Id { get; private set; }

    public Guid SubscriptionId { get; private set; }

    public NewsletterConsentEventType Type { get; private set; }

    public DateTime OccurredAtUtc { get; private set; }

    public ConsentSource Source { get; private set; }

    public ConsentMethod Method { get; private set; }

    /// <summary>Privacy-policy version shown when the event happened (null for system events).</summary>
    public string? PolicyVersion { get; private set; }

    public string? Language { get; private set; }

    internal static NewsletterConsentEvent Create(
        Guid subscriptionId,
        NewsletterConsentEventType type,
        DateTime occurredAtUtc,
        ConsentSource source,
        ConsentMethod method,
        string? policyVersion,
        string? language)
        => new()
        {
            Id = Guid.NewGuid(),
            SubscriptionId = subscriptionId,
            Type = type,
            OccurredAtUtc = occurredAtUtc,
            Source = source,
            Method = method,
            PolicyVersion = policyVersion,
            Language = language
        };
}
