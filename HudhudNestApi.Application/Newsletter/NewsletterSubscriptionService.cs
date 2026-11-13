using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Newsletter;
using HudhudNestApi.Domain.Newsletter.Entities;
using Microsoft.Extensions.Logging;

namespace HudhudNestApi.Application.Newsletter;

/// <summary>
/// Newsletter consent lifecycle (double opt-in, withdrawal, status). See <see cref="NewsletterSubscription"/> for the
/// rules. Logs never contain the address or a token, only the subscription id.
/// </summary>
public sealed class NewsletterSubscriptionService : INewsletterSubscriptionService
{
    private readonly INewsletterSubscriptionRepository _subscriptions;
    private readonly INewsletterMailer _mailer;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;
    private readonly ILogger<NewsletterSubscriptionService> _logger;

    public NewsletterSubscriptionService(
        INewsletterSubscriptionRepository subscriptions,
        INewsletterMailer mailer,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        ILogger<NewsletterSubscriptionService> logger)
    {
        _subscriptions = subscriptions;
        _mailer = mailer;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _logger = logger;
    }

    public async Task<NewsletterRequestOutcome> RequestAsync(NewsletterRequest request, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var hash = NewsletterSubscription.HashEmail(request.Email);
        var subscription = await _subscriptions.GetByEmailHashAsync(hash, ct);

        string? token;
        if (subscription is null)
        {
            subscription = NewsletterSubscription.Request(
                request.Email, request.UserId, request.Language ?? "ar", request.PolicyVersion,
                request.Source, request.Method, now, out var newToken);
            _subscriptions.Add(subscription);
            token = newToken;
        }
        else
        {
            token = subscription.RequestAgain(
                request.Email, request.UserId, request.Language ?? subscription.Language, request.PolicyVersion,
                request.Source, request.Method, now);
        }

        await _unitOfWork.SaveChangesAsync(ct);

        if (token is null)
            return NewsletterRequestOutcome.AlreadyActive;

        var sent = await _mailer.SendConfirmationAsync(
            subscription.Email!, subscription.Language, token, subscription.UnsubscribeToken, ct);

        if (!sent)
        {
            _logger.LogWarning("Newsletter confirmation e-mail was not accepted for subscription {SubscriptionId}.", subscription.Id);
            return NewsletterRequestOutcome.ConfirmationNotSent;
        }

        return NewsletterRequestOutcome.ConfirmationSent;
    }

    public async Task<NewsletterConfirmOutcome> ConfirmAsync(string token, ConsentSource source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128)
            return NewsletterConfirmOutcome.InvalidOrExpired;

        var subscription = await _subscriptions.GetByConfirmationTokenHashAsync(NewsletterSubscription.HashToken(token.Trim()), ct);
        if (subscription is null)
            return NewsletterConfirmOutcome.InvalidOrExpired;

        if (subscription.Status == NewsletterSubscriptionStatus.Active)
            return NewsletterConfirmOutcome.AlreadyActive;

        if (!subscription.Confirm(token.Trim(), source, _clock.GetUtcNow().UtcDateTime))
            return NewsletterConfirmOutcome.InvalidOrExpired;

        await _unitOfWork.SaveChangesAsync(ct);
        _logger.LogInformation("Newsletter subscription {SubscriptionId} confirmed.", subscription.Id);
        return NewsletterConfirmOutcome.Confirmed;
    }

    public async Task<NewsletterUnsubscribeOutcome> UnsubscribeByTokenAsync(string token, ConsentSource source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128)
            return NewsletterUnsubscribeOutcome.InvalidToken;

        var subscription = await _subscriptions.GetByUnsubscribeTokenAsync(token.Trim(), ct);
        if (subscription is null)
            return NewsletterUnsubscribeOutcome.InvalidToken;

        if (!subscription.Unsubscribe(source, ConsentMethod.UnsubscribeLink, _clock.GetUtcNow().UtcDateTime))
            return NewsletterUnsubscribeOutcome.AlreadyUnsubscribed;

        await _unitOfWork.SaveChangesAsync(ct);
        _logger.LogInformation("Newsletter subscription {SubscriptionId} withdrawn by link.", subscription.Id);
        return NewsletterUnsubscribeOutcome.Unsubscribed;
    }

    public async Task<int> UnsubscribeUserAsync(Guid userId, ConsentSource source, ConsentMethod method, CancellationToken ct = default)
    {
        var subscriptions = await _subscriptions.GetByUserIdAsync(userId, ct);
        var now = _clock.GetUtcNow().UtcDateTime;
        var changed = 0;
        foreach (var subscription in subscriptions)
        {
            if (subscription.Unsubscribe(source, method, now))
                changed++;
        }

        if (changed > 0)
            await _unitOfWork.SaveChangesAsync(ct);

        return changed;
    }

    public async Task<NewsletterStatusDto> GetForUserAsync(Guid userId, CancellationToken ct = default)
    {
        var subscriptions = await _subscriptions.GetByUserIdAsync(userId, ct);
        var current = subscriptions
            .OrderByDescending(s => s.Status == NewsletterSubscriptionStatus.Active)
            .ThenByDescending(s => s.RequestedAtUtc)
            .FirstOrDefault();

        return current is null
            ? new NewsletterStatusDto("None", null, null, null, null)
            : new NewsletterStatusDto(
                current.Status.ToString(),
                current.Language,
                AsUtc(current.RequestedAtUtc),
                current.ConfirmedAtUtc is { } c ? AsUtc(c) : null,
                current.UnsubscribedAtUtc is { } u ? AsUtc(u) : null);
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
