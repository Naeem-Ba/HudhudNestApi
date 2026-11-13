using System.Net;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Application.Newsletter;
using HudhudNestApi.Domain.Newsletter.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HudhudNestApi.Infrastructure.Newsletter;

/// <summary>Builds the public links used in newsletter e-mails from <c>Frontend:BaseUrl</c>.</summary>
public sealed class NewsletterLinks
{
    public const string OneClickBaseUrlKey = "Newsletter:OneClickUnsubscribeBaseUrl";

    private readonly IConfiguration _configuration;

    public NewsletterLinks(IConfiguration configuration) => _configuration = configuration;

    private string FrontendBase => (_configuration["Frontend:BaseUrl"] ?? "https://hudhudnest.com").TrimEnd('/');

    public string Confirm(string token) => $"{FrontendBase}/newsletter/confirm?token={Uri.EscapeDataString(token)}";

    public string Unsubscribe(string token) => $"{FrontendBase}/newsletter/unsubscribe?token={Uri.EscapeDataString(token)}";

    public string PrivacyPolicy => $"{FrontendBase}/privacy-policy";

    /// <summary>
    /// RFC 8058 one-click target (the API's POST endpoint), only when configured. Without it, marketing mail carries a
    /// List-Unsubscribe link to the unsubscribe page but no List-Unsubscribe-Post header.
    /// </summary>
    public string? OneClick(string token)
    {
        var baseUrl = _configuration[OneClickBaseUrlKey];
        return string.IsNullOrWhiteSpace(baseUrl)
            ? null
            : $"{baseUrl.TrimEnd('/')}/api/newsletter/unsubscribe/one-click?token={Uri.EscapeDataString(token)}";
    }
}

/// <summary>The double opt-in e-mail, in the subscriber's language.</summary>
public sealed class NewsletterMailer : INewsletterMailer
{
    private readonly IApplicationEmailSender _sender;
    private readonly NewsletterLinks _links;
    private readonly ILogger<NewsletterMailer> _logger;

    public NewsletterMailer(IApplicationEmailSender sender, NewsletterLinks links, ILogger<NewsletterMailer> logger)
    {
        _sender = sender;
        _links = links;
        _logger = logger;
    }

    public async Task<bool> SendConfirmationAsync(
        string email,
        string language,
        string confirmationToken,
        string unsubscribeToken,
        CancellationToken ct = default)
    {
        var text = NewsletterMailText.For(language);
        var confirmUrl = _links.Confirm(confirmationToken);
        var unsubscribeUrl = _links.Unsubscribe(unsubscribeToken);
        var body = NewsletterMailText.Layout(
            text,
            $"<p>{Encode(text.ConfirmIntro)}</p>" +
            $"<p><a href=\"{Encode(confirmUrl)}\" style=\"display:inline-block;padding:12px 20px;background:#0B3D59;color:#fff;text-decoration:none;border-radius:6px\">{Encode(text.ConfirmButton)}</a></p>" +
            $"<p style=\"color:#555\">{Encode(text.ConfirmExpiry)}</p>" +
            $"<p style=\"color:#555\">{Encode(text.ConfirmIgnore)}</p>" +
            $"<p style=\"color:#555\">{Encode(text.NotMe)} <a href=\"{Encode(unsubscribeUrl)}\">{Encode(text.UnsubscribeLink)}</a></p>",
            _links.PrivacyPolicy);

        var plain = string.Join("\n\n", text.ConfirmIntro, confirmUrl, text.ConfirmExpiry, text.ConfirmIgnore, $"{text.NotMe} {unsubscribeUrl}", text.Footer, _links.PrivacyPolicy);

        try
        {
            await _sender.SendEmailAsync(new EmailMessage(email, text.ConfirmSubject, body, plain), ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never log the address or the token.
            _logger.LogWarning(ex, "Sending the newsletter confirmation e-mail failed.");
            return false;
        }
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}

/// <summary>
/// Sends marketing e-mail, and only to active, confirmed subscriptions (see <see cref="IMarketingEmailSender"/>).
/// Adds the unsubscribe footer and List-Unsubscribe headers to every message.
/// </summary>
public sealed class MarketingEmailSender : IMarketingEmailSender
{
    private readonly INewsletterSubscriptionRepository _subscriptions;
    private readonly IApplicationEmailSender _sender;
    private readonly NewsletterLinks _links;
    private readonly ILogger<MarketingEmailSender> _logger;

    public MarketingEmailSender(
        INewsletterSubscriptionRepository subscriptions,
        IApplicationEmailSender sender,
        NewsletterLinks links,
        ILogger<MarketingEmailSender> logger)
    {
        _subscriptions = subscriptions;
        _sender = sender;
        _links = links;
        _logger = logger;
    }

    public async Task<bool> SendAsync(string email, string subject, string htmlBody, string textBody, CancellationToken ct = default)
    {
        var subscription = await _subscriptions.GetByEmailHashAsync(NewsletterSubscription.HashEmail(email), ct);
        if (subscription is null || !subscription.CanReceiveMarketing)
        {
            _logger.LogInformation("Marketing e-mail suppressed: no active, confirmed subscription for the recipient.");
            return false;
        }

        var text = NewsletterMailText.For(subscription.Language);
        var unsubscribeUrl = _links.Unsubscribe(subscription.UnsubscribeToken);
        var oneClick = _links.OneClick(subscription.UnsubscribeToken);

        var headers = new Dictionary<string, string>
        {
            ["List-Unsubscribe"] = oneClick is null ? $"<{unsubscribeUrl}>" : $"<{oneClick}>, <{unsubscribeUrl}>"
        };
        if (oneClick is not null)
            headers["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click";

        var html = htmlBody +
            $"<hr/><p style=\"font-size:12px;color:#666\">{WebUtility.HtmlEncode(text.MarketingFooter)} " +
            $"<a href=\"{WebUtility.HtmlEncode(unsubscribeUrl)}\">{WebUtility.HtmlEncode(text.UnsubscribeLink)}</a></p>" +
            $"<p style=\"font-size:12px;color:#666\">{WebUtility.HtmlEncode(text.Footer)}</p>";
        var plain = $"{textBody}\n\n{text.MarketingFooter} {unsubscribeUrl}\n{text.Footer}";

        try
        {
            await _sender.SendEmailAsync(new EmailMessage(subscription.Email!, subject, html, plain, headers), ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Marketing e-mail to subscription {SubscriptionId} failed.", subscription.Id);
            return false;
        }
    }
}

internal sealed record NewsletterMailText(
    string Lang,
    string Dir,
    string ConfirmSubject,
    string ConfirmIntro,
    string ConfirmButton,
    string ConfirmExpiry,
    string ConfirmIgnore,
    string MarketingFooter,
    string UnsubscribeLink,
    string Footer,
    string PrivacyLink,
    string NotMe)
{
    private static readonly NewsletterMailText Ar = new(
        "ar", "rtl",
        "هدهد نيست — أكِّد اشتراكك في القائمة البريدية",
        "طلبتَ تلقّي القائمة البريدية من هدهد نيست (أخبار المنصة، والعروض، والتحديثات). لن نرسل إليك أي رسالة تسويقية قبل أن تؤكد ذلك بالضغط على الزر التالي.",
        "أؤكد اشتراكي",
        "ينتهي هذا الرابط بعد 72 ساعة.",
        "إن لم تطلب ذلك فتجاهل هذه الرسالة؛ لن تُشترك ولن نراسلك تسويقيًا.",
        "تصلك هذه الرسالة لأنك اشتركت وأكدت اشتراكك في القائمة البريدية لهدهد نيست. يمكنك إلغاء الاشتراك في أي وقت:",
        "إلغاء الاشتراك",
        "هدهد نيست (HudhudNest) · دمشق، الجمهورية العربية السورية · privacy@hudhudnest.com",
        "سياسة الخصوصية",
        "لم تطلب ذلك وتريد ألا يُستخدم عنوانك لهذا الغرض مجددًا؟");

    private static readonly NewsletterMailText En = new(
        "en", "ltr",
        "HudhudNest: confirm your newsletter subscription",
        "You asked to receive the HudhudNest newsletter (platform news, offers and updates). We will not send you any marketing e-mail until you confirm with the button below.",
        "Confirm my subscription",
        "This link expires after 72 hours.",
        "If you did not ask for this, ignore this e-mail: you will not be subscribed and will not receive marketing from us.",
        "You receive this e-mail because you subscribed to and confirmed the HudhudNest newsletter. You can unsubscribe at any time:",
        "Unsubscribe",
        "HudhudNest (هدهد نيست) · Damascus, Syrian Arab Republic · privacy@hudhudnest.com",
        "Privacy Policy",
        "Did not ask for this and want this address blocked from further requests?");

    private static readonly NewsletterMailText De = new(
        "de", "ltr",
        "HudhudNest: Bitte bestätigen Sie Ihre Newsletter-Anmeldung",
        "Sie haben den Newsletter von HudhudNest angefordert (Neuigkeiten zur Plattform, Angebote und Updates). Wir senden Ihnen keine Werbe-E-Mail, bevor Sie dies über die folgende Schaltfläche bestätigen.",
        "Anmeldung bestätigen",
        "Dieser Link ist 72 Stunden gültig.",
        "Wenn Sie das nicht angefordert haben, ignorieren Sie diese E-Mail: Sie werden nicht angemeldet und erhalten keine Werbung von uns.",
        "Sie erhalten diese E-Mail, weil Sie den Newsletter von HudhudNest abonniert und bestätigt haben. Sie können sich jederzeit abmelden:",
        "Abmelden",
        "HudhudNest (هدهد نيست) · Damaskus, Arabische Republik Syrien · privacy@hudhudnest.com",
        "Datenschutzerklärung",
        "Nicht von Ihnen angefordert und Sie möchten weitere Anfragen für diese Adresse sperren?");

    private static readonly NewsletterMailText Tr = new(
        "tr", "ltr",
        "HudhudNest: bülten aboneliğinizi onaylayın",
        "HudhudNest bültenini (platform haberleri, teklifler ve güncellemeler) almak istediniz. Aşağıdaki düğmeyle onaylamadan size hiçbir pazarlama e-postası göndermeyeceğiz.",
        "Aboneliğimi onaylıyorum",
        "Bu bağlantı 72 saat sonra geçerliliğini yitirir.",
        "Bunu siz istemediyseniz bu e-postayı dikkate almayın: abone olmazsınız ve sizden pazarlama iletisi almazsınız.",
        "Bu e-postayı HudhudNest bültenine abone olup aboneliğinizi onayladığınız için alıyorsunuz. Aboneliğinizi istediğiniz zaman iptal edebilirsiniz:",
        "Abonelikten çık",
        "HudhudNest (هدهد نيست) · Şam, Suriye Arap Cumhuriyeti · privacy@hudhudnest.com",
        "Gizlilik Politikası",
        "Bunu siz istemediniz ve bu adresin yeniden kullanılmasını engellemek mi istiyorsunuz?");

    public static NewsletterMailText For(string? language) => NewsletterSubscription.NormalizeLanguage(language) switch
    {
        "en" => En,
        "de" => De,
        "tr" => Tr,
        _ => Ar
    };

    public static string Layout(NewsletterMailText text, string inner, string privacyUrl)
        => $"<html lang=\"{text.Lang}\" dir=\"{text.Dir}\"><body style=\"font-family:Arial,'Noto Sans Arabic',sans-serif;line-height:1.7;color:#222\">" +
           inner +
           $"<hr/><p style=\"font-size:12px;color:#666\">{WebUtility.HtmlEncode(text.Footer)} · <a href=\"{WebUtility.HtmlEncode(privacyUrl)}\">{WebUtility.HtmlEncode(text.PrivacyLink)}</a></p>" +
           "</body></html>";
}
