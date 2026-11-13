using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Compliance.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Newsletter;
using HudhudNestApi.Domain.Newsletter.Entities;
using HudhudNestApi.Domain.Users.Entities;
using Xunit;

namespace HudhudNestApi.Application.Tests.Newsletter;

/// <summary>Domain rules of marketing consent (legal review 2026-11-13): double opt-in, withdrawal, suppression.</summary>
public sealed class NewsletterSubscriptionTests
{
    private static readonly DateTime T0 = new(2026, 11, 13, 10, 0, 0, DateTimeKind.Utc);

    private static NewsletterSubscription NewPending(out string token, string email = "Person@Example.com")
        => NewsletterSubscription.Request(email, null, "de", "2026-11-13", ConsentSource.Web, ConsentMethod.UncheckedCheckbox, T0, out token);

    [Fact]
    public void Request_StartsPending_NormalisesEmail_AndCannotReceiveMarketing()
    {
        var s = NewPending(out var token);

        Assert.Equal(NewsletterSubscriptionStatus.Pending, s.Status);
        Assert.Equal("person@example.com", s.Email);
        Assert.Equal(NewsletterSubscription.HashEmail(" PERSON@example.com "), s.EmailHash);
        Assert.False(s.CanReceiveMarketing);
        Assert.False(string.IsNullOrWhiteSpace(token));
        Assert.NotEqual(token, s.ConfirmationTokenHash);
        Assert.Equal(NewsletterSubscription.HashToken(token), s.ConfirmationTokenHash);
        var evt = Assert.Single(s.Events);
        Assert.Equal(NewsletterConsentEventType.Requested, evt.Type);
        Assert.Equal("2026-11-13", evt.PolicyVersion);
        Assert.Equal("de", evt.Language);
        Assert.Equal(ConsentMethod.UncheckedCheckbox, evt.Method);
    }

    [Fact]
    public void Request_RejectsInvalidEmailOrMissingPolicyVersion()
    {
        Assert.Throws<DomainException>(() => NewsletterSubscription.Request("no-at-sign", null, "ar", "v1", ConsentSource.Web, ConsentMethod.UncheckedCheckbox, T0, out _));
        Assert.Throws<DomainException>(() => NewsletterSubscription.Request("a@b.de", null, "ar", " ", ConsentSource.Web, ConsentMethod.UncheckedCheckbox, T0, out _));
    }

    [Fact]
    public void Confirm_WithRightToken_Activates_AndRecordsEvidence()
    {
        var s = NewPending(out var token);

        Assert.True(s.Confirm(token, ConsentSource.Android, T0.AddHours(1)));

        Assert.Equal(NewsletterSubscriptionStatus.Active, s.Status);
        Assert.True(s.CanReceiveMarketing);
        Assert.Null(s.ConfirmationTokenHash);
        Assert.Equal(T0.AddHours(1), s.ConfirmedAtUtc);
        Assert.Contains(s.Events, e => e.Type == NewsletterConsentEventType.Confirmed && e.Method == ConsentMethod.EmailConfirmationLink && e.Source == ConsentSource.Android);
    }

    [Fact]
    public void Confirm_WithWrongOrExpiredToken_DoesNothing()
    {
        var s = NewPending(out var token);

        Assert.False(s.Confirm("wrong", ConsentSource.Web, T0.AddMinutes(1)));
        Assert.False(s.Confirm(token, ConsentSource.Web, T0.Add(NewsletterSubscription.ConfirmationLifetime).AddSeconds(1)));
        Assert.Equal(NewsletterSubscriptionStatus.Pending, s.Status);
        Assert.False(s.CanReceiveMarketing);
    }

    [Fact]
    public void Unsubscribe_IsImmediate_Idempotent_AndKeepsTheRow()
    {
        var s = NewPending(out var token);
        s.Confirm(token, ConsentSource.Web, T0.AddMinutes(5));

        Assert.True(s.Unsubscribe(ConsentSource.Web, ConsentMethod.UnsubscribeLink, T0.AddDays(1)));
        Assert.False(s.Unsubscribe(ConsentSource.Web, ConsentMethod.UnsubscribeLink, T0.AddDays(2)));

        Assert.Equal(NewsletterSubscriptionStatus.Unsubscribed, s.Status);
        Assert.False(s.CanReceiveMarketing);
        Assert.Equal(T0.AddDays(1), s.UnsubscribedAtUtc);
        Assert.Single(s.Events, e => e.Type == NewsletterConsentEventType.Withdrawn);
    }

    [Fact]
    public void RequestAgain_AfterWithdrawal_NeedsANewConfirmation_AndRotatesTheUnsubscribeToken()
    {
        var s = NewPending(out var token);
        s.Confirm(token, ConsentSource.Web, T0.AddMinutes(5));
        var oldUnsubscribe = s.UnsubscribeToken;
        s.Unsubscribe(ConsentSource.Web, ConsentMethod.UnsubscribeLink, T0.AddDays(1));

        var newToken = s.RequestAgain("person@example.com", null, "en", "2026-12-01", ConsentSource.Web, ConsentMethod.UncheckedCheckbox, T0.AddDays(10));

        Assert.NotNull(newToken);
        Assert.Equal(NewsletterSubscriptionStatus.Pending, s.Status);
        Assert.False(s.CanReceiveMarketing);
        Assert.NotEqual(oldUnsubscribe, s.UnsubscribeToken);
        Assert.Equal("en", s.Language);
        Assert.Equal("2026-12-01", s.PolicyVersion);
        Assert.True(s.Confirm(newToken!, ConsentSource.Web, T0.AddDays(10).AddMinutes(1)));
    }

    [Fact]
    public void RequestAgain_WhenActive_SendsNothing()
    {
        var s = NewPending(out var token);
        s.Confirm(token, ConsentSource.Web, T0.AddMinutes(5));

        Assert.Null(s.RequestAgain("person@example.com", null, "ar", "v2", ConsentSource.Web, ConsentMethod.UncheckedCheckbox, T0.AddDays(1)));
        Assert.Equal(NewsletterSubscriptionStatus.Active, s.Status);
    }

    [Fact]
    public void EraseEmail_OnlyAfterWithdrawal_KeepsHashAndEvents()
    {
        var s = NewPending(out var token);
        s.Confirm(token, ConsentSource.Web, T0.AddMinutes(5));
        Assert.False(s.EraseEmail(ConsentMethod.RetentionPolicy, T0.AddDays(1)));

        s.Unsubscribe(ConsentSource.Web, ConsentMethod.AccountSettings, T0.AddDays(1));
        var hash = s.EmailHash;

        Assert.True(s.EraseEmail(ConsentMethod.RetentionPolicy, T0.AddYears(3)));
        Assert.Null(s.Email);
        Assert.Null(s.UserId);
        Assert.Equal(hash, s.EmailHash);
        Assert.Equal(4, s.Events.Count);
        Assert.False(s.CanReceiveMarketing);
    }

    [Fact]
    public void ConsentRecord_StoresLanguageAndMethod_AndIgnoresUnknownLanguages()
    {
        var record = ConsentRecord.Create(Guid.NewGuid(), ConsentPolicyType.TermsOfService, "2026-11-13", ConsentSource.Ios, T0, "tr-TR", ConsentMethod.UncheckedCheckbox);
        Assert.Equal("tr", record.Language);
        Assert.Equal(ConsentMethod.UncheckedCheckbox, record.Method);

        var legacy = ConsentRecord.Create(Guid.NewGuid(), ConsentPolicyType.PrivacyPolicy, "v", ConsentSource.Web, T0, "fr");
        Assert.Null(legacy.Language);
        Assert.Null(legacy.Method);
    }

    [Fact]
    public void LegalHold_RequiresReason_AndReleaseIsIdempotent()
    {
        Assert.Throws<DomainException>(() => LegalHold.Place(Guid.NewGuid(), " ", Guid.NewGuid(), T0));

        var hold = LegalHold.Place(Guid.NewGuid(), "Dispute #12", Guid.NewGuid(), T0);
        Assert.True(hold.IsActive);
        var admin = Guid.NewGuid();
        Assert.True(hold.Release(admin, T0.AddDays(1)));
        Assert.False(hold.Release(Guid.NewGuid(), T0.AddDays(2)));
        Assert.Equal(admin, hold.ReleasedByUserId);
        Assert.Equal(T0.AddDays(1), hold.ReleasedAtUtc);
    }
}
