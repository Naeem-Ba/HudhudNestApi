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
    private readonly string? _trackingUrl;
    private readonly LeadTrackingCodes _codes;
    private readonly ILogger<LeadCustomerNotifier> _logger;

    public LeadCustomerNotifier(
        INotificationService notifications, IApplicationEmailSender email, IConfiguration configuration, IHostEnvironment environment,
        LeadTrackingCodes codes, ILogger<LeadCustomerNotifier> logger)
    {
        _codes = codes;
        _notifications = notifications;
        _email = email;
        _realMailProvider = AuthInfrastructureRegistration.ResolveEmailProvider(configuration, environment) is "Smtp" or "Resend";
        var baseUrl = configuration["Frontend:BaseUrl"]?.Trim().TrimEnd('/');
        _trackingUrl = Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? $"{baseUrl}/request/track" : null;
        _logger = logger;
    }

    public async Task<LeadCustomerNoticeResult> SendAsync(
        LeadCustomerNoticeKind kind, LeadCustomerNoticeContext context, CancellationToken ct = default)
    {
        var result = LeadCustomerNoticeResult.NoChannel;
        var (type, key, dedupe) = kind switch
        {
            LeadCustomerNoticeKind.ConfirmCompletion => (NotificationType.LeadConfirmCompletion, NotificationKeys.LeadConfirmCompletion, $"lead-confirm:{context.LeadId:N}"),
            LeadCustomerNoticeKind.ClosedUnconfirmed => (NotificationType.LeadClosedUnconfirmed, NotificationKeys.LeadClosedUnconfirmed, $"lead-closed-unconfirmed:{context.LeadId:N}"),
            _ => (NotificationType.LeadStillFollowing, NotificationKeys.LeadStillFollowing, $"lead-following:{context.LeadId:N}"),
        };

        if (context.UserId is { } id)
        {
            try
            {
                await _notifications.NotifyLeadLifecycleAsync(
                    id, type,
                    NotificationText.Of(key, ("ref", NotificationText.FromLiteral(context.ReferenceCode)), ("days", context.GraceDays)),
                    context.LeadId, dedupe, ct);
                return LeadCustomerNoticeResult.Delivered;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "In-app customer notice failed. LeadId={LeadId}, Kind={Kind}", context.LeadId, kind);
                result = LeadCustomerNoticeResult.Failed;
            }
        }

        // "Please confirm" without a way to confirm would only mislead: with tracking off there is no link, so nothing is sent.
        var link = TrackingLink(context.ReferenceCode);
        if (kind == LeadCustomerNoticeKind.ConfirmCompletion && link is null) return result;

        if (!string.IsNullOrWhiteSpace(context.Email) && _realMailProvider && IsValidAddress(context.Email))
        {
            try
            {
                var (subject, body) = Compose(kind, context.Language, context.ReferenceCode, context.GraceDays);
                // The link opens the request directly (signed token after '#', never sent to a server). Without a tracking key there
                // is nothing to open it with, so the message carries no link rather than one that asks for a code the visitor never got.
                if (link is not null) body += $"\n\n{link}";
                await _email.SendEmailAsync(new EmailMessage(context.Email.Trim(), subject, $"<p>{WebUtility.HtmlEncode(body).Replace("\n", "<br />")}</p>", body), ct);
                return LeadCustomerNoticeResult.Delivered;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "E-mail customer notice failed. LeadId={LeadId}, Kind={Kind}", context.LeadId, kind);
                result = LeadCustomerNoticeResult.Failed;
            }
        }

        return result;
    }

    public async Task<LeadCustomerNoticeResult> SendTrackingCodeAsync(LeadTrackingCodeMail mail, CancellationToken ct = default)
    {
        if (!_realMailProvider || !IsValidAddress(mail.Email)) return LeadCustomerNoticeResult.NoChannel;
        try
        {
            var (subject, body) = ComposeTrackingCode(mail.Language, mail.ReferenceCode, mail.Code);
            if (TrackingLink(mail.ReferenceCode) is { } link) body += $"\n\n{link}";
            await _email.SendEmailAsync(new EmailMessage(mail.Email.Trim(), subject, $"<p>{WebUtility.HtmlEncode(body).Replace("\n", "<br />")}</p>", body), ct);
            return LeadCustomerNoticeResult.Delivered;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never log the message or the code: only that it failed and for which request.
            _logger.LogError(ex, "Tracking code e-mail failed. LeadId={LeadId}", mail.LeadId);
            return LeadCustomerNoticeResult.Failed;
        }
    }

    private string? TrackingLink(string referenceCode)
        => _trackingUrl is not null && _codes.IssueLink(referenceCode) is { } token
            ? $"{_trackingUrl}?ref={Uri.EscapeDataString(referenceCode)}#k={token}"
            : null;

    internal static (string Subject, string Body) ComposeTrackingCode(string language, string reference, string code)
    {
        var lang = (language ?? "ar").ToLowerInvariant();
        return lang switch
        {
            "en" => ($"Your tracking code for request {reference}",
                $"Request number: {reference}\nTracking code: {code}\n\nKeep this code: with the request number it is the only way to follow your request without an account. HudhudNest will never ask you for it by phone or message."),
            "de" => ($"Ihr Tracking-Code für Anfrage {reference}",
                $"Anfragenummer: {reference}\nTracking-Code: {code}\n\nBewahren Sie diesen Code auf: Zusammen mit der Anfragenummer ist er die einzige Möglichkeit, Ihre Anfrage ohne Konto zu verfolgen. HudhudNest fragt Sie nie telefonisch oder per Nachricht danach."),
            "tr" => ($"{reference} numaralı talebinizin takip kodu",
                $"Talep numarası: {reference}\nTakip kodu: {code}\n\nBu kodu saklayın: talep numarasıyla birlikte, hesap olmadan talebinizi takip etmenin tek yoludur. HudhudNest bunu sizden telefonla veya mesajla asla istemez."),
            _ => ($"رمز تتبع طلبك {reference}",
                $"رقم الطلب: {reference}\nرمز التتبع: {code}\n\nاحتفظ بهذا الرمز: هو مع رقم الطلب الطريقة الوحيدة لمتابعة طلبك دون حساب. لن يطلبه منك هدهد نست هاتفيًا أو برسالة أبدًا."),
        };
    }

    private static bool IsValidAddress(string value)
        => MailAddress.TryCreate(value.Trim(), out var address) && address.Address.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static (string Subject, string Body) Compose(LeadCustomerNoticeKind kind, string language, string reference, int days)
    {
        var lang = (language ?? "ar").ToLowerInvariant();
        return kind switch
        {
            LeadCustomerNoticeKind.ConfirmCompletion => lang switch
            {
                "en" => ($"Please confirm your request {reference}",
                    $"An office told us it completed your request ({reference}). Can you confirm? Open your request and tell us whether you agreed or are still searching. If we do not hear from you within {days} days we will close it on the office's word, without your confirmation."),
                "de" => ($"Bitte bestätigen Sie Ihre Anfrage {reference}",
                    $"Ein Büro hat uns mitgeteilt, dass es Ihre Anfrage ({reference}) erledigt hat. Können Sie das bestätigen? Öffnen Sie Ihre Anfrage und sagen Sie uns, ob Sie sich geeinigt haben oder weiter suchen. Hören wir innerhalb von {days} Tagen nichts von Ihnen, schließen wir sie auf Aussage des Büros ohne Ihre Bestätigung."),
                "tr" => ($"{reference} numaralı talebinizi onaylayın",
                    $"Bir ofis talebinizi ({reference}) tamamladığını bildirdi. Onaylıyor musunuz? Talebinizi açıp anlaşıp anlaşmadığınızı veya aramaya devam edip etmediğinizi bildirin. {days} gün içinde sizden haber alamazsak talebi ofisin beyanına dayanarak, onayınız olmadan kapatırız."),
                _ => ($"يرجى تأكيد طلبك {reference}",
                    $"أبلغنا أحد المكاتب بأنه أنجز طلبك ({reference}). هل تؤكد ذلك؟ افتح طلبك وأخبرنا إن كنت اتفقت فعلًا أو ما زلت تبحث. إن لم نسمع منك خلال {days} أيام نغلق الطلب بناءً على إفادة المكتب دون تأكيد منك."),
            },
            LeadCustomerNoticeKind.ClosedUnconfirmed => lang switch
            {
                "en" => ($"Your request {reference} was closed",
                    $"Your request ({reference}) was closed on the office's word, without your confirmation. If you are still searching, contact us or send a new request."),
                "de" => ($"Ihre Anfrage {reference} wurde geschlossen",
                    $"Ihre Anfrage ({reference}) wurde auf Aussage des Büros ohne Ihre Bestätigung geschlossen. Wenn Sie weiter suchen, kontaktieren Sie uns oder senden Sie eine neue Anfrage."),
                "tr" => ($"{reference} numaralı talebiniz kapatıldı",
                    $"Talebiniz ({reference}) ofisin beyanına dayanarak, onayınız olmadan kapatıldı. Hâlâ arıyorsanız bizimle iletişime geçin veya yeni bir talep gönderin."),
                _ => ($"أُغلق طلبك {reference}",
                    $"أُغلق طلبك ({reference}) بناءً على إفادة المكتب، دون تأكيد منك. إن كنت ما زلت تبحث فتواصل معنا أو أرسل طلبًا جديدًا."),
            },
            _ => lang switch
            {
                "en" => ($"Your request {reference} is still being followed",
                    $"We are still following your request ({reference}) and are working to help you get a reply as soon as possible."),
                "de" => ($"Ihre Anfrage {reference} wird weiter verfolgt",
                    $"Wir verfolgen Ihre Anfrage ({reference}) weiterhin und bemühen uns, Ihnen so bald wie möglich zu einer Antwort zu verhelfen."),
                "tr" => ($"{reference} numaralı talebiniz takip ediliyor",
                    $"Talebinizi ({reference}) takip etmeyi sürdürüyoruz ve en kısa sürede bir yanıt almanıza yardımcı olmaya çalışıyoruz."),
                _ => ($"طلبك {reference} ما زال قيد المتابعة",
                    $"ما زلنا نتابع طلبك ({reference})، ونسعى إلى مساعدتك في الحصول على رد في أقرب وقت ممكن."),
            },
        };
    }
}
