using HudhudNestApi.Application.Auth.Commands.ForgotPassword;
using HudhudNestApi.Application.Auth.Phone;
using HudhudNestApi.Infrastructure.Admin;
using HudhudNestApi.Infrastructure.Email;
using HudhudNestApi.Infrastructure.Email.Templates;
using HudhudNestApi.Application.Admin.Interfaces;

namespace HudhudNestApi.Auth.Tests.Infrastructure.Email;

/// <summary>
/// Turkish (tr) is the fourth language of every message the API writes itself: confirmation, password reset,
/// the four security alerts, admin notices and the one-time-code SMS. These tests pin that a Turkish reader gets
/// Turkish (not Arabic, English or German), that the actionable parts (links, contacts, numbers) survive, and
/// that the other languages are unchanged.
/// </summary>
public sealed class TurkishEmailTemplatesTests
{
    private const string Url = "https://app.example.com/auth/verify-email?userId=abc&token=xyz";

    // Words that appear in the English/German/Arabic originals but must never leak into a Turkish message.
    private static readonly string[] Foreign =
    [
        "Hello ", "Hallo ", "مرحبًا", "Your account", "Ihr Konto", "حسابك", "Change Password", "Passwort ändern", "WARNING", "WARNUNG",
        "Confirm your email", "Bestätigen Sie", "Reset your password", "Passwort zurücksetzen"
    ];

    private static void AssertTurkish(string text)
    {
        Assert.False(string.IsNullOrWhiteSpace(text));
        foreach (var word in Foreign)
            Assert.DoesNotContain(word, text);
        // Turkish-only letters prove it was written in Turkish and survived the file encoding.
        Assert.Matches("[ğışİüöç]", text);
        Assert.DoesNotContain(((char)0xFFFD).ToString(), text); // replacement character = lost encoding
    }

    // ------------------------------------------------------------------ confirmation

    [Theory]
    [InlineData("tr", "tr")]
    [InlineData("TR", "tr")]
    [InlineData("tr-TR", "tr")]
    [InlineData("tr_TR", "tr")]
    public void Confirmation_AcceptsTurkishTags(string tag, string expected) =>
        Assert.Equal(expected, EmailConfirmationTemplate.NormalizeLanguage(tag));

    [Fact]
    public void Confirmation_Turkish_IsASingleLanguageMessage_AndKeepsTheLink()
    {
        var html = EmailConfirmationTemplate.BuildHtml(Url, "tr");
        var text = EmailConfirmationTemplate.BuildText(Url, "tr");

        Assert.Contains("lang=\"tr\"", html);
        Assert.Contains("dir=\"ltr\"", html);
        Assert.Contains("E-posta adresinizi doğrulayın", html);
        Assert.Contains("E-posta adresinizi doğrulayın", text);
        Assert.Contains("verify-email?userId=abc&amp;token=xyz", html);
        Assert.Contains(Url, text);
        // Single-language: none of the other three headings is present.
        Assert.DoesNotContain("أكِّد بريدك الإلكتروني", html);
        Assert.DoesNotContain("Confirm your email address", html);
        Assert.DoesNotContain("E-Mail-Adresse bestätigen", html);
        Assert.Equal("HudhudNest hesabınızı etkinleştirmek için e-posta adresinizi doğrulayın", EmailConfirmationTemplate.SubjectFor("tr"));
    }

    [Fact]
    public void Confirmation_OtherLanguages_AreUnchanged()
    {
        Assert.Contains("E-Mail-Adresse bestätigen", EmailConfirmationTemplate.BuildHtml(Url, "de"));
        Assert.Contains("Confirm your email address", EmailConfirmationTemplate.BuildHtml(Url, "en"));
        Assert.Contains("أكِّد بريدك الإلكتروني", EmailConfirmationTemplate.BuildHtml(Url, "ar"));
        // An unknown language keeps the bilingual Arabic + English message, as before.
        var unknown = EmailConfirmationTemplate.BuildHtml(Url, "fr");
        Assert.Contains("أكِّد بريدك الإلكتروني", unknown);
        Assert.Contains("Confirm your email address", unknown);
        Assert.DoesNotContain("doğrulayın", unknown);
    }

    // ------------------------------------------------------------------ password reset

    [Fact]
    public void PasswordReset_Turkish_SubjectBodyAndLink()
    {
        const string url = "https://app.example.com/reset-password?email=a%40b.c&token=t";

        Assert.Equal("tr", PasswordResetEmailTemplate.Resolve("tr-TR"));
        Assert.Equal("HudhudNest: Parolanızı sıfırlayın", PasswordResetEmailTemplate.SubjectFor("tr"));

        var html = PasswordResetEmailTemplate.BuildHtml("tr", "Ayşe", url);
        Assert.Contains("lang=\"tr\" dir=\"ltr\"", html);
        Assert.Contains("Merhaba Ayşe,", html);
        Assert.Contains("Parolanızı sıfırlayın", html);
        Assert.Contains("href=\"https://app.example.com/reset-password?email=a%40b.c&amp;token=t\"", html);
        AssertTurkish(html);

        Assert.Contains("Merhaba,", PasswordResetEmailTemplate.BuildHtml("tr", null, url));
        // A display name is HTML-encoded, whatever the language.
        Assert.DoesNotContain("<b>", PasswordResetEmailTemplate.BuildHtml("tr", "<b>x</b>", url));
    }

    [Fact]
    public void PasswordReset_UnknownLanguage_StillFallsBackToArabic() =>
        Assert.Equal("إعادة تعيين كلمة المرور في هدهد نيست", PasswordResetEmailTemplate.SubjectFor("fr"));

    // ------------------------------------------------------------------ security alerts

    [Fact]
    public void FailedLogin_Turkish_EveryAttemptCount()
    {
        foreach (var attempts in new[] { 1, 3, 4 })
        {
            var (subject, body) = SecurityAlertTemplates.FailedLogin("tr", "Ayşe", attempts, "10.0.0.5", new DateTime(2027, 3, 4, 9, 5, 0, DateTimeKind.Utc));

            AssertTurkish(subject + body);
            Assert.Contains("Merhaba Ayşe,", body);
            Assert.Contains("10.0.0.5", body);
            Assert.Contains("2027-03-04 09:05", body);
            Assert.Contains("[CHANGE_PASSWORD_LINK]", body);
            Assert.Contains("[SECURITY_DASHBOARD_LINK]", body);
            Assert.Contains("[REVOKE_SESSIONS_LINK]", body);
        }

        Assert.Equal("⚠️ Güvenlik uyarısı: Hesabınıza 3 başarısız giriş denemesi", SecurityAlertTemplates.FailedLogin("tr", "A", 3, null, DateTime.UtcNow).Subject);
        Assert.Contains("Bilinmiyor", SecurityAlertTemplates.FailedLogin("tr", "A", 3, null, DateTime.UtcNow).Body);
    }

    [Fact]
    public void PasswordChangeRequest_Turkish_KeepsTheLinkAndContact()
    {
        var (subject, body) = SecurityAlertTemplates.PasswordChangeRequest("tr", "Ayşe", "https://hudhudnest.com/reset?x=1", 5, "1.2.3.4");

        AssertTurkish(subject + body);
        Assert.Contains("https://hudhudnest.com/reset?x=1", body);
        Assert.Contains("1.2.3.4", body);
        Assert.Contains("security@hudhudnest.com", body);
        Assert.Contains("KİLİTLİ (15 dakika)", body);
        Assert.StartsWith("🔴 ACİL", SecurityAlertTemplates.PasswordChangeRequest("tr", "A", "x", 4, null).Subject);
        Assert.StartsWith("🔒", SecurityAlertTemplates.PasswordChangeRequest("tr", "A", "x", 3, null).Subject);
    }

    [Fact]
    public void AccountLocked_Turkish_ShowsMinutesAndUnlockTime()
    {
        var unlock = new DateTime(2027, 3, 4, 9, 20, 0, DateTimeKind.Utc);
        var (subject, body) = SecurityAlertTemplates.AccountLocked("tr", "Ayşe", unlock, "1.2.3.4", 15);

        AssertTurkish(subject + body);
        Assert.Contains("15 dakika", body);
        Assert.Contains("2027-03-04 09:20 UTC", body);
        Assert.Contains("[PASSWORD_RESET_LINK]", body);
        Assert.Contains("support@hudhudnest.com", body);
        Assert.Contains("Otomatik", SecurityAlertTemplates.AccountLocked("tr", "A", null, null, 15).Body);
    }

    [Fact]
    public void PasswordChanged_Turkish()
    {
        var (subject, body) = SecurityAlertTemplates.PasswordChanged("tr", "Ayşe", new DateTime(2027, 3, 4, 9, 5, 0, DateTimeKind.Utc));

        Assert.Equal("✅ Parola başarıyla değiştirildi", subject);
        AssertTurkish(body);
        Assert.Contains("2027-03-04 09:05 UTC", body);
        Assert.Contains("support@hudhudnest.com", body);
    }

    [Fact]
    public void SecurityAlerts_OtherLanguagesAndTheArabicFallback_AreUnchanged()
    {
        Assert.Equal("✅ Passwort erfolgreich geändert", SecurityAlertTemplates.PasswordChanged("de", "A", DateTime.UtcNow).Subject);
        Assert.Equal("✅ Password Changed Successfully", SecurityAlertTemplates.PasswordChanged("en", "A", DateTime.UtcNow).Subject);
        Assert.Equal("✅ تم تغيير كلمة المرور بنجاح", SecurityAlertTemplates.PasswordChanged("ar", "A", DateTime.UtcNow).Subject);
        Assert.Equal("✅ تم تغيير كلمة المرور بنجاح", SecurityAlertTemplates.PasswordChanged("fr", "A", DateTime.UtcNow).Subject);
        Assert.Equal("ar", SecurityAlertTemplates.Resolve(null));
        Assert.Equal("tr", SecurityAlertTemplates.Resolve("tr-TR"));
    }

    // ------------------------------------------------------------------ admin notices

    [Fact]
    public void AdminNotice_Turkish_NamesActorTargetAndAction()
    {
        foreach (var action in Enum.GetValues<AdminAccountAction>())
        {
            var owner = AdminActionEmailNotifier.Compose("tr", action, true, "a***@x.test", "t***@x.test", "roller: Admin");
            var admin = AdminActionEmailNotifier.Compose("tr", action, false, "boss@x.test", "victim@x.test", null);

            AssertTurkish(owner.Subject + owner.Body);
            AssertTurkish(admin.Subject + admin.Body);
            Assert.Contains("a***@x.test", owner.Body);
            Assert.Contains("Ayrıntılar: roller: Admin", owner.Body);
            Assert.Contains("boss@x.test", admin.Body);
            Assert.Contains("victim@x.test", admin.Subject);
        }

        Assert.Contains("rol değişikliği", AdminActionEmailNotifier.Compose("tr", AdminAccountAction.RoleChanged, true, "a", "b", null).Subject);
        Assert.Contains("devre dışı bırakma", AdminActionEmailNotifier.Compose("tr", AdminAccountAction.Disabled, true, "a", "b", null).Subject);
        Assert.Contains("yeniden etkinleştirme", AdminActionEmailNotifier.Compose("tr", AdminAccountAction.Enabled, true, "a", "b", null).Subject);
    }

    // ------------------------------------------------------------------ one-time-code SMS

    [Theory]
    [InlineData("tr", "HudhudNest doğrulama kodu: 123456 (5 dakika geçerli)")]
    [InlineData("tr-TR", "HudhudNest doğrulama kodu: 123456 (5 dakika geçerli)")]
    [InlineData("de", "HudhudNest Bestätigungscode: 123456 (5 Minuten gültig)")]
    [InlineData("en", "HudhudNest verification code: 123456 (valid for 5 minutes)")]
    [InlineData("ar", "رمز التحقق: 123456 — صالح 5 دقائق")]
    [InlineData(null, "رمز التحقق: 123456 — صالح 5 دقائق")]
    [InlineData("fr", "رمز التحقق: 123456 — صالح 5 دقائق")]
    public void OtpSms_UsesTheReadersLanguage(string? language, string expected) =>
        Assert.Equal(expected, OtpMessageText.Sms(language, "123456"));

    [Fact]
    public void OtpMessageLanguage_StoresTurkish()
    {
        var holder = new OtpMessageLanguage { Value = "tr-TR" };
        Assert.Equal("tr", holder.Value);
    }
}
