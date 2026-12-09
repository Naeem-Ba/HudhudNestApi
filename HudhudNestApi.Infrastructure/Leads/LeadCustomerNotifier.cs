using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Auth;
using HudhudNestApi.Infrastructure.Email;

namespace HudhudNestApi.Infrastructure.Leads;

/// <summary>
/// "We are still following your request": an in-app notice for the signed-in customer, an e-mail for a visitor who left a valid
/// address, nothing (the tracking page shows the same words) for everyone else. E-mail is used only when a real mail provider is
/// configured: the development console sender would write the address into the log. The text carries the reference only, never
/// the name, phone or the tracking code, and never promises an answer. A failure is returned, not thrown.
/// </summary>
public sealed class LeadCustomerNotifier : ILeadCustomerNotifier
{
    private readonly INotificationService _notifications;
    private readonly IApplicationEmailSender _email;
    private readonly bool _realMailProvider;
    private readonly ILogger<LeadCustomerNotifier> _logger;

    public LeadCustomerNotifier(
        INotificationService notifications, IApplicationEmailSender email, IConfiguration configuration, IHostEnvironment environment,
        ILogger<LeadCustomerNotifier> logger)
    {
        _notifications = notifications;
        _email = email;
        _realMailProvider = AuthInfrastructureRegistration.ResolveEmailProvider(configuration, environment) is "Smtp" or "Resend";
        _logger = logger;
    }

    public async Task<LeadCustomerNoticeResult> SendStillFollowingAsync(
        Guid leadId, string referenceCode, Guid? userId, string? email, string language, CancellationToken ct = default)
    {
        var result = LeadCustomerNoticeResult.NoChannel;

        if (userId is { } id)
        {
            try
            {
                await _notifications.NotifyLeadLifecycleAsync(
                    id, NotificationType.LeadStillFollowing,
                    NotificationText.Of(NotificationKeys.LeadStillFollowing, ("ref", NotificationText.FromLiteral(referenceCode))),
                    leadId, $"lead-following:{leadId:N}", ct);
                return LeadCustomerNoticeResult.Delivered;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "In-app follow-up notice failed. LeadId={LeadId}", leadId);
                result = LeadCustomerNoticeResult.Failed;
            }
        }

        if (!string.IsNullOrWhiteSpace(email) && _realMailProvider && IsValidAddress(email))
        {
            try
            {
                var (subject, body) = Compose(language, referenceCode);
                await _email.SendEmailAsync(new EmailMessage(email.Trim(), subject, $"<p>{WebUtility.HtmlEncode(body)}</p>", body), ct);
                return LeadCustomerNoticeResult.Delivered;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "E-mail follow-up notice failed. LeadId={LeadId}", leadId);
                result = LeadCustomerNoticeResult.Failed;
            }
        }

        return result;
    }

    private static bool IsValidAddress(string value)
        => MailAddress.TryCreate(value.Trim(), out var address) && address.Address.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase);

    private static (string Subject, string Body) Compose(string language, string reference) => (language ?? "ar").ToLowerInvariant() switch
    {
        "en" => ($"Your request {reference} is still being followed",
            $"We are still following your request ({reference}) and are working to help you get a reply as soon as possible."),
        "de" => ($"Ihre Anfrage {reference} wird weiter verfolgt",
            $"Wir verfolgen Ihre Anfrage ({reference}) weiterhin und bemühen uns, Ihnen so bald wie möglich zu einer Antwort zu verhelfen."),
        "tr" => ($"{reference} numaralı talebiniz takip ediliyor",
            $"Talebinizi ({reference}) takip etmeyi sürdürüyoruz ve en kısa sürede bir yanıt almanıza yardımcı olmaya çalışıyoruz."),
        _ => ($"طلبك {reference} ما زال قيد المتابعة",
            $"ما زلنا نتابع طلبك ({reference})، ونسعى إلى مساعدتك في الحصول على رد في أقرب وقت ممكن."),
    };
}
