using System.Security.Cryptography;
using System.Text;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Domain.Newsletter.Entities;

/// <summary>
/// One e-mail address's consent to receive HudhudNest marketing e-mails (newsletter, offers, product news).
///
/// Kept apart from <see cref="Users.Entities.ConsentRecord"/> on purpose: accepting the Terms or acknowledging the
/// Privacy Policy is never marketing consent, and marketing consent is never a condition of an account.
///
/// Rules this entity enforces:
/// - Double opt-in: a new or renewed request is <see cref="NewsletterSubscriptionStatus.Pending"/> until the link in
///   the confirmation e-mail is opened. Only <see cref="NewsletterSubscriptionStatus.Active"/> may receive marketing
///   (<see cref="CanReceiveMarketing"/>).
/// - One row per address (unique <see cref="EmailHash"/>), so repeated sign-ups never create duplicates.
/// - Withdrawal is immediate and idempotent and keeps the row: an unsubscribed row is the suppression entry.
/// - Every change appends a <see cref="NewsletterConsentEvent"/>; nothing in the trail is edited.
/// - The address itself can be erased after the evidence period (<see cref="EraseEmail"/>); the SHA-256 hash stays so
///   the address remains suppressed if it is ever imported again.
///
/// Tokens: the confirmation token activates consent, so only its SHA-256 hash is stored. The unsubscribe token is
/// stored as is, because every marketing e-mail must carry it in its footer; the worst a leak allows is unsubscribing
/// someone, which is the safe direction.
/// </summary>
public sealed class NewsletterSubscription
{
    public const int MaxEmailLength = 254;
    public static readonly TimeSpan ConfirmationLifetime = TimeSpan.FromHours(72);

    private readonly List<NewsletterConsentEvent> _events = new();

    private NewsletterSubscription() { }

    public Guid Id { get; private set; }

    /// <summary>Normalised (trimmed, lower-case) address; null once erased.</summary>
    public string? Email { get; private set; }

    /// <summary>Hex SHA-256 of the normalised address. Unique. Survives erasure as the suppression key.</summary>
    public string EmailHash { get; private set; } = string.Empty;

    /// <summary>The account that asked, when the request came from a signed-in user or from registration.</summary>
    public Guid? UserId { get; private set; }

    public NewsletterSubscriptionStatus Status { get; private set; }

    /// <summary>Language of the confirmation e-mail and of future newsletters (ar, en, de, tr).</summary>
    public string Language { get; private set; } = "ar";

    /// <summary>Privacy-policy version shown on the form of the latest request.</summary>
    public string PolicyVersion { get; private set; } = string.Empty;

    public DateTime RequestedAtUtc { get; private set; }

    public DateTime? ConfirmedAtUtc { get; private set; }

    public DateTime? UnsubscribedAtUtc { get; private set; }

    public DateTime? EmailErasedAtUtc { get; private set; }

    public string? ConfirmationTokenHash { get; private set; }

    public DateTime? ConfirmationExpiresAtUtc { get; private set; }

    public string UnsubscribeToken { get; private set; } = string.Empty;

    public IReadOnlyCollection<NewsletterConsentEvent> Events => _events.AsReadOnly();

    public bool CanReceiveMarketing => Status == NewsletterSubscriptionStatus.Active && Email is not null;

    public static string NormalizeEmail(string email)
        => (email ?? string.Empty).Trim().ToLowerInvariant();

    public static string HashEmail(string email)
        => HashToken(NormalizeEmail(email));

    public static string HashToken(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? string.Empty))).ToLowerInvariant();

    /// <summary>
    /// Starts a subscription in <see cref="NewsletterSubscriptionStatus.Pending"/>. Returns the raw confirmation token,
    /// which exists only in the confirmation e-mail.
    /// </summary>
    public static NewsletterSubscription Request(
        string email,
        Guid? userId,
        string language,
        string policyVersion,
        ConsentSource source,
        ConsentMethod method,
        DateTime nowUtc,
        out string confirmationToken)
    {
        var normalized = NormalizeEmail(email);
        if (normalized.Length is 0 or > MaxEmailLength || !normalized.Contains('@'))
            throw new DomainException("A valid e-mail address is required.");

        if (string.IsNullOrWhiteSpace(policyVersion))
            throw new DomainException("PolicyVersion is required.");

        var subscription = new NewsletterSubscription
        {
            Id = Guid.NewGuid(),
            Email = normalized,
            EmailHash = HashToken(normalized),
            UserId = userId,
            UnsubscribeToken = NewToken()
        };

        confirmationToken = subscription.StartPending(language, policyVersion, source, method, nowUtc);
        return subscription;
    }

    /// <summary>
    /// A new request for an address that already has a row. Active stays active (returns null: nothing to confirm,
    /// nothing is sent). Pending gets a fresh confirmation token. Unsubscribed goes back to Pending, so an earlier
    /// withdrawal is only lifted by a new, confirmed consent.
    /// </summary>
    public string? RequestAgain(
        string email,
        Guid? userId,
        string language,
        string policyVersion,
        ConsentSource source,
        ConsentMethod method,
        DateTime nowUtc)
    {
        if (Status == NewsletterSubscriptionStatus.Active)
            return null;

        var normalized = NormalizeEmail(email);
        if (HashToken(normalized) != EmailHash)
            throw new DomainException("The address does not belong to this subscription.");

        if (string.IsNullOrWhiteSpace(policyVersion))
            throw new DomainException("PolicyVersion is required.");

        Email = normalized;
        EmailErasedAtUtc = null;
        UserId ??= userId;

        if (Status == NewsletterSubscriptionStatus.Unsubscribed)
        {
            // A fresh unsubscribe token: links in e-mails sent before the withdrawal stop meaning anything.
            UnsubscribeToken = NewToken();
            UnsubscribedAtUtc = null;
            ConfirmedAtUtc = null;
        }

        return StartPending(language, policyVersion, source, method, nowUtc);
    }

    /// <summary>Opens the double opt-in link. Returns false when the token is wrong or expired.</summary>
    public bool Confirm(string confirmationToken, ConsentSource source, DateTime nowUtc)
    {
        if (Status != NewsletterSubscriptionStatus.Pending ||
            ConfirmationTokenHash is null ||
            ConfirmationExpiresAtUtc is null ||
            ConfirmationExpiresAtUtc < nowUtc ||
            !FixedTimeEquals(HashToken(confirmationToken), ConfirmationTokenHash))
        {
            return false;
        }

        Status = NewsletterSubscriptionStatus.Active;
        ConfirmedAtUtc = nowUtc;
        ConfirmationTokenHash = null;
        ConfirmationExpiresAtUtc = null;
        AddEvent(NewsletterConsentEventType.Confirmed, nowUtc, source, ConsentMethod.EmailConfirmationLink, PolicyVersion);
        return true;
    }

    /// <summary>Withdraws at once. Idempotent: a second call keeps the first timestamp and adds no event.</summary>
    public bool Unsubscribe(ConsentSource source, ConsentMethod method, DateTime nowUtc)
    {
        if (Status == NewsletterSubscriptionStatus.Unsubscribed)
            return false;

        Status = NewsletterSubscriptionStatus.Unsubscribed;
        UnsubscribedAtUtc = nowUtc;
        ConfirmationTokenHash = null;
        ConfirmationExpiresAtUtc = null;
        AddEvent(NewsletterConsentEventType.Withdrawn, nowUtc, source, method, null);
        return true;
    }

    /// <summary>
    /// Removes the address itself, keeping the hash (suppression) and the event trail. Only for a withdrawn
    /// subscription: an active one is still in use.
    /// </summary>
    public bool EraseEmail(ConsentMethod method, DateTime nowUtc)
    {
        if (Status != NewsletterSubscriptionStatus.Unsubscribed || Email is null)
            return false;

        Email = null;
        UserId = null;
        EmailErasedAtUtc = nowUtc;
        AddEvent(NewsletterConsentEventType.EmailErased, nowUtc, ConsentSource.Web, method, null);
        return true;
    }

    private string StartPending(
        string language,
        string policyVersion,
        ConsentSource source,
        ConsentMethod method,
        DateTime nowUtc)
    {
        var token = NewToken();
        Status = NewsletterSubscriptionStatus.Pending;
        Language = NormalizeLanguage(language);
        PolicyVersion = policyVersion.Trim();
        RequestedAtUtc = nowUtc;
        ConfirmationTokenHash = HashToken(token);
        ConfirmationExpiresAtUtc = nowUtc.Add(ConfirmationLifetime);
        AddEvent(NewsletterConsentEventType.Requested, nowUtc, source, method, PolicyVersion);
        return token;
    }

    private void AddEvent(
        NewsletterConsentEventType type,
        DateTime nowUtc,
        ConsentSource source,
        ConsentMethod method,
        string? policyVersion)
        => _events.Add(NewsletterConsentEvent.Create(Id, type, nowUtc, source, method, policyVersion, Language));

    public static string NormalizeLanguage(string? language)
    {
        var code = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (code.Length > 2)
            code = code[..2];
        return code is "ar" or "en" or "de" or "tr" ? code : "ar";
    }

    private static string NewToken()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static bool FixedTimeEquals(string a, string b)
        => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}
