using HudhudNestApi.Application.Leads;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Site;

namespace HudhudNestApi.Application.Tests.Leads;

public sealed class LeadDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("+963", "944 123 456", "+963944123456")]
    [InlineData("963", "0944123456", "+963944123456")]
    [InlineData("+49", "0171 2345678", "+491712345678")]
    [InlineData("+963", "+49 171 2345678", "+491712345678")]
    [InlineData("+963", "0049 171 2345678", "+491712345678")]
    [InlineData("", "944123456", "")]
    [InlineData("+963", "", "")]
    [InlineData("+963", "abc", "")]
    public void BuildPhone_joins_dial_code_and_number_without_a_trunk_zero(string code, string number, string expected)
        => Assert.Equal(expected, SubmitPublicLeadCommandHandler.BuildPhone(code, number));

    [Fact]
    public void Reference_has_the_HN_prefix_and_no_look_alike_characters()
    {
        var bytes = new byte[PublicLead.ReferenceLength];
        for (var seed = 0; seed < 200; seed++)
        {
            Random.Shared.NextBytes(bytes);
            var reference = PublicLead.BuildReference(bytes);
            Assert.StartsWith("HN-", reference);
            Assert.Equal(3 + PublicLead.ReferenceLength, reference.Length);
            Assert.DoesNotContain(reference[3..], c => "01OIL".Contains(c));
        }
    }

    [Theory]
    [InlineData(SiteSocialPlatform.Facebook, "https://www.facebook.com/hudhudnest", true)]
    [InlineData(SiteSocialPlatform.Facebook, "https://fb.me/hudhudnest", true)]
    [InlineData(SiteSocialPlatform.Instagram, "https://instagram.com/hudhudnest/", true)]
    [InlineData(SiteSocialPlatform.TikTok, "https://www.tiktok.com/@hudhudnest", true)]
    [InlineData(SiteSocialPlatform.YouTube, "https://youtu.be/abc", true)]
    [InlineData(SiteSocialPlatform.Facebook, "https://www.facebook.com/profile.php?id=61596973014686", true)]
    [InlineData(SiteSocialPlatform.Instagram, "https://www.instagram.com/hudhudnest/", true)]
    [InlineData(SiteSocialPlatform.X, "https://x.com/Hudhudnest", true)]
    [InlineData(SiteSocialPlatform.X, "https://twitter.com/Hudhudnest", true)]
    [InlineData(SiteSocialPlatform.X, "https://x.com.evil.example/Hudhudnest", false)]
    [InlineData(SiteSocialPlatform.X, "https://notx.com/Hudhudnest", false)]
    [InlineData(SiteSocialPlatform.X, "https://www.facebook.com/hudhudnest", false)]
    [InlineData(SiteSocialPlatform.Facebook, "http://www.facebook.com/hudhudnest", false)]
    [InlineData(SiteSocialPlatform.Facebook, "https://facebook.com.evil.example/x", false)]
    [InlineData(SiteSocialPlatform.Facebook, "https://evilfacebook.com/x", false)]
    [InlineData(SiteSocialPlatform.Instagram, "https://www.facebook.com/x", false)]
    [InlineData(SiteSocialPlatform.Facebook, "https://user:pass@facebook.com/x", false)]
    [InlineData(SiteSocialPlatform.Facebook, "https://facebook.com:8443/x", false)]
    [InlineData(SiteSocialPlatform.Facebook, "javascript:alert(1)", false)]
    [InlineData(SiteSocialPlatform.Facebook, "", false)]
    [InlineData(SiteSocialPlatform.Facebook, "not a url", false)]
    public void Social_link_accepts_only_https_on_the_platforms_own_domain(SiteSocialPlatform platform, string url, bool expected)
        => Assert.Equal(expected, SiteSocialLink.TryNormalize(platform, url, out var normalized) && normalized.StartsWith("https://"));

    [Fact]
    public void Opening_a_lead_marks_it_viewed_once()
    {
        var assignment = LeadAssignment.Create(Guid.NewGuid(), Guid.NewGuid(), LeadMatchLevel.Governorate, 1, 1, null, Now);
        var user = Guid.NewGuid();

        Assert.True(assignment.MarkViewed(user, Now));
        Assert.Equal(LeadAssignmentStatus.Viewed, assignment.Status);
        Assert.False(assignment.MarkViewed(Guid.NewGuid(), Now.AddHours(1)));
        Assert.Equal(Now, assignment.ViewedAt);
        Assert.Equal(user, assignment.ViewedByUserId);
    }

    [Fact]
    public void An_office_can_never_move_a_lead_back_to_new()
    {
        var assignment = LeadAssignment.Create(Guid.NewGuid(), Guid.NewGuid(), LeadMatchLevel.Governorate, 1, 1, null, Now);
        Assert.Throws<DomainException>(() => assignment.ChangeStatus(LeadAssignmentStatus.New, LeadContactOutcome.None, Guid.NewGuid(), Now));
    }

    [Fact]
    public void First_contact_time_is_set_once_and_closing_sets_the_closed_time()
    {
        var assignment = LeadAssignment.Create(Guid.NewGuid(), Guid.NewGuid(), LeadMatchLevel.Governorate, 1, 1, null, Now);
        var actor = Guid.NewGuid();

        var previous = assignment.ChangeStatus(LeadAssignmentStatus.Contacted, LeadContactOutcome.Reached, actor, Now.AddMinutes(10));
        Assert.Equal(LeadAssignmentStatus.New, previous);
        Assert.Equal(Now.AddMinutes(10), assignment.FirstContactedAt);
        Assert.Null(assignment.ClosedAt);

        assignment.ChangeStatus(LeadAssignmentStatus.Completed, LeadContactOutcome.None, actor, Now.AddHours(2));
        Assert.Equal(Now.AddMinutes(10), assignment.FirstContactedAt);
        Assert.Equal(Now.AddHours(2), assignment.ClosedAt);
        Assert.Equal(LeadContactOutcome.Reached, assignment.LastOutcome);

        assignment.ChangeStatus(LeadAssignmentStatus.InProgress, LeadContactOutcome.None, actor, Now.AddHours(3));
        Assert.Null(assignment.ClosedAt);
    }

    [Fact]
    public void Setting_the_same_status_without_an_outcome_changes_nothing()
    {
        var assignment = LeadAssignment.Create(Guid.NewGuid(), Guid.NewGuid(), LeadMatchLevel.Governorate, 1, 1, null, Now);
        assignment.ChangeStatus(LeadAssignmentStatus.Contacted, LeadContactOutcome.None, Guid.NewGuid(), Now);
        var stamp = assignment.UpdatedAt;
        assignment.ChangeStatus(LeadAssignmentStatus.Contacted, LeadContactOutcome.None, Guid.NewGuid(), Now.AddHours(1));
        Assert.Equal(stamp, assignment.UpdatedAt);
    }

    [Fact]
    public void A_failed_notification_keeps_a_short_reason_and_a_success_clears_it()
    {
        var assignment = LeadAssignment.Create(Guid.NewGuid(), Guid.NewGuid(), LeadMatchLevel.Governorate, 1, 1, null, Now);
        assignment.MarkNotifyFailed(new string('x', 500), Now);
        Assert.Equal(1, assignment.NotifyAttempts);
        Assert.Equal(200, assignment.NotifyLastError!.Length);
        assignment.MarkNotified(Now.AddMinutes(1));
        Assert.Null(assignment.NotifyLastError);
        Assert.NotNull(assignment.NotifiedAt);
    }
    private static PublicLead NewLead(bool marketing = true, string? version = "2026-12-07")
        => PublicLead.Create(
            "HN-ABCDEFGH", LeadKind.Buy, "  Test Visitor ", "+963944000111", LeadPreferredContact.Phone, "visitor@example.com",
            LeadContactTime.Anytime, 1, null, null, null, null, 1000, 2000, "usd", "two bedrooms", null, null, null, "ar",
            marketing, "key-0123456789abcdef", "hash", Now, version);

    [Fact]
    public void A_new_lead_records_which_policy_version_was_shown_and_when_marketing_was_agreed()
    {
        var lead = NewLead();
        Assert.Equal("2026-12-07", lead.PrivacyPolicyVersion);
        Assert.Equal(Now, lead.PrivacyConsentAt);
        Assert.Equal(Now, lead.MarketingConsentAt);

        var without = NewLead(marketing: false, version: " ");
        Assert.Null(without.MarketingConsentAt);
        Assert.Null(without.PrivacyPolicyVersion);
    }

    [Fact]
    public void Withdrawing_marketing_keeps_the_evidence_and_the_request_and_only_works_once()
    {
        var lead = NewLead();
        Assert.True(lead.WithdrawMarketingConsent(Now.AddDays(1)));
        Assert.False(lead.MarketingConsent);
        Assert.Equal(Now.AddDays(1), lead.MarketingConsentWithdrawnAt);
        Assert.Equal(Now, lead.MarketingConsentAt);
        Assert.Equal(LeadStatus.Received, lead.Status);
        Assert.False(lead.WithdrawMarketingConsent(Now.AddDays(2)));
        Assert.Equal(Now.AddDays(1), lead.MarketingConsentWithdrawnAt);

        Assert.False(NewLead(marketing: false).WithdrawMarketingConsent(Now));
    }

    [Fact]
    public void Erasing_removes_every_personal_field_keeps_the_statistics_and_is_idempotent()
    {
        var lead = NewLead();
        lead.MarkDistributed(2, Now);

        Assert.True(lead.ErasePersonalData(Now.AddDays(400)));

        Assert.Equal(PublicLead.ErasedName, lead.FullName);
        Assert.Equal(PublicLead.ErasedPhone, lead.PhoneE164);
        Assert.Null(lead.Email);
        Assert.Null(lead.Details);
        Assert.Equal(string.Empty, lead.ClientKeyHash);
        Assert.False(lead.MarketingConsent);
        Assert.Equal(Now.AddDays(400), lead.PersonalDataErasedAt);
        // Kept for counts and reports.
        Assert.Equal(LeadKind.Buy, lead.Kind);
        Assert.Equal(1, lead.GovernorateId);
        Assert.Equal(1000, lead.BudgetMin);
        Assert.Equal("USD", lead.CurrencyCode);
        Assert.Equal(LeadStatus.Distributed, lead.Status);
        Assert.Equal(1, lead.DistributionRounds);
        Assert.Equal("HN-ABCDEFGH", lead.ReferenceCode);

        // A second erase changes nothing, not even the timestamp.
        Assert.False(lead.ErasePersonalData(Now.AddDays(500)));
        Assert.Equal(Now.AddDays(400), lead.PersonalDataErasedAt);
    }
}
