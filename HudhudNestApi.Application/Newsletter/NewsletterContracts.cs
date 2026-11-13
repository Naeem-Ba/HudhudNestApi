using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Newsletter.Entities;

namespace HudhudNestApi.Application.Newsletter;

public interface INewsletterSubscriptionRepository
{
    void Add(NewsletterSubscription subscription);

    Task<NewsletterSubscription?> GetByEmailHashAsync(string emailHash, CancellationToken ct = default);

    Task<NewsletterSubscription?> GetByConfirmationTokenHashAsync(string tokenHash, CancellationToken ct = default);

    Task<NewsletterSubscription?> GetByUnsubscribeTokenAsync(string token, CancellationToken ct = default);

    /// <summary>All subscriptions linked to an account (normally zero or one).</summary>
    Task<IReadOnlyList<NewsletterSubscription>> GetByUserIdAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>Sends the double opt-in e-mail. A service e-mail, not marketing: it only asks to confirm a request.</summary>
public interface INewsletterMailer
{
    Task<bool> SendConfirmationAsync(
        string email,
        string language,
        string confirmationToken,
        string unsubscribeToken,
        CancellationToken ct = default);
}

public sealed record NewsletterRequest(
    string Email,
    Guid? UserId,
    string? Language,
    string PolicyVersion,
    ConsentSource Source,
    ConsentMethod Method);

public enum NewsletterRequestOutcome
{
    /// <summary>A confirmation e-mail was (re)sent.</summary>
    ConfirmationSent = 1,

    /// <summary>The address is already confirmed; nothing was sent.</summary>
    AlreadyActive = 2,

    /// <summary>The confirmation e-mail could not be handed to the provider; the request is stored as pending.</summary>
    ConfirmationNotSent = 3
}

public enum NewsletterConfirmOutcome
{
    Confirmed = 1,
    AlreadyActive = 2,
    InvalidOrExpired = 3
}

public enum NewsletterUnsubscribeOutcome
{
    Unsubscribed = 1,
    AlreadyUnsubscribed = 2,
    InvalidToken = 3
}

/// <summary>What a signed-in user sees about their own subscription. No token is ever returned.</summary>
public sealed record NewsletterStatusDto(
    string Status,
    string? Language,
    DateTime? RequestedAtUtc,
    DateTime? ConfirmedAtUtc,
    DateTime? UnsubscribedAtUtc);

public interface INewsletterSubscriptionService
{
    Task<NewsletterRequestOutcome> RequestAsync(NewsletterRequest request, CancellationToken ct = default);

    Task<NewsletterConfirmOutcome> ConfirmAsync(string token, ConsentSource source, CancellationToken ct = default);

    Task<NewsletterUnsubscribeOutcome> UnsubscribeByTokenAsync(string token, ConsentSource source, CancellationToken ct = default);

    /// <summary>Withdraws every subscription linked to the account. Returns how many changed.</summary>
    Task<int> UnsubscribeUserAsync(Guid userId, ConsentSource source, ConsentMethod method, CancellationToken ct = default);

    Task<NewsletterStatusDto> GetForUserAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>
/// The only door to marketing e-mail. Every marketing send must go through it: it refuses any address that is not an
/// active, confirmed subscription (so a pending, withdrawn or unknown address can never get marketing), and it adds
/// the unsubscribe link to every message. Service e-mails (confirmation, password reset, security alerts, booking
/// notices) do not use it and are never blocked by a withdrawal.
/// </summary>
public interface IMarketingEmailSender
{
    /// <returns>True when sent; false when the address may not receive marketing or the provider refused.</returns>
    Task<bool> SendAsync(string email, string subject, string htmlBody, string textBody, CancellationToken ct = default);
}
