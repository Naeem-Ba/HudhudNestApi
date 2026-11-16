using HudhudNestApi.Application.Agencies.Profile;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Agencies.Profile;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Application.Tests.Agencies;

/// <summary>Offices directory P4: the rules every website, social link and opening hour passes through.</summary>
public sealed class AgencyProfileRulesTests
{
    [Theory]
    [InlineData("office.example.sy", "https://office.example.sy/")]
    [InlineData("  https://Office.Example.sy/about  ", "https://office.example.sy/about")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Website_IsHttpsOnly_AndNormalised(string? raw, string? expected)
    {
        Assert.True(AgencyContactLinks.TryNormalizeWebsite(raw, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("http://office.example.sy")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://office.example.sy")]
    [InlineData("https://user:pw@office.example.sy")]
    [InlineData("https://office.example.sy:8443")]
    [InlineData("https://192.168.1.10")]
    [InlineData("localhost")]
    public void Website_RefusesAnythingElse(string raw)
        => Assert.False(AgencyContactLinks.TryNormalizeWebsite(raw, out _));

    [Theory]
    [InlineData(AgencySocialNetwork.Facebook, "facebook.com/office", "https://facebook.com/office")]
    [InlineData(AgencySocialNetwork.Facebook, "https://m.facebook.com/office", "https://m.facebook.com/office")]
    [InlineData(AgencySocialNetwork.Instagram, "@office.sy", "https://instagram.com/office.sy")]
    [InlineData(AgencySocialNetwork.Telegram, "@office_sy", "https://t.me/office_sy")]
    [InlineData(AgencySocialNetwork.X, "https://twitter.com/office", "https://twitter.com/office")]
    [InlineData(AgencySocialNetwork.TikTok, "@office", "https://www.tiktok.com/@office")]
    [InlineData(AgencySocialNetwork.YouTube, "https://youtu.be/abc", "https://youtu.be/abc")]
    [InlineData(AgencySocialNetwork.WhatsApp, "+963 944 123 456", "+963944123456")]
    [InlineData(AgencySocialNetwork.WhatsApp, "00963-944-123-456", "+963944123456")]
    public void SocialLinks_AreNormalised(AgencySocialNetwork network, string raw, string expected)
    {
        Assert.True(AgencyContactLinks.TryNormalize(network, raw, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(AgencySocialNetwork.Facebook, "https://evil.example/facebook.com")]
    [InlineData(AgencySocialNetwork.Facebook, "https://facebook.com.evil.example/office")]
    [InlineData(AgencySocialNetwork.Facebook, "https://notfacebook.com/office")]
    [InlineData(AgencySocialNetwork.Facebook, "https://facebook.com")]
    [InlineData(AgencySocialNetwork.Facebook, "http://facebook.com/office")]
    [InlineData(AgencySocialNetwork.Instagram, "@bad handle")]
    [InlineData(AgencySocialNetwork.LinkedIn, "@office")]
    [InlineData(AgencySocialNetwork.Telegram, "https://instagram.com/office")]
    [InlineData(AgencySocialNetwork.WhatsApp, "0944123456")]
    [InlineData(AgencySocialNetwork.WhatsApp, "+0944123456")]
    [InlineData(AgencySocialNetwork.WhatsApp, "https://wa.me/963944123456")]
    public void SocialLinks_RefuseOtherDomainsAndForms(AgencySocialNetwork network, string raw)
        => Assert.False(AgencyContactLinks.TryNormalize(network, raw, out _));

    [Fact]
    public void Agency_StoresOnlyNormalisedLinks_AndRefusesAHalfValidSave()
    {
        var agency = Agency.Create("Office", "office", Guid.NewGuid(), "SY", DateTime.UtcNow);
        agency.SetContactLinks("office.example.sy", new Dictionary<AgencySocialNetwork, string?>
        {
            [AgencySocialNetwork.WhatsApp] = "00963944123456",
            [AgencySocialNetwork.Facebook] = "",
        }, DateTime.UtcNow);

        Assert.Equal("https://office.example.sy/", agency.Website);
        var links = agency.GetSocialLinks();
        Assert.Single(links);
        Assert.Equal("+963944123456", links[AgencySocialNetwork.WhatsApp]);

        Assert.Throws<DomainException>(() => agency.SetContactLinks("office.example.sy",
            new Dictionary<AgencySocialNetwork, string?> { [AgencySocialNetwork.Facebook] = "https://evil.example/x" }, DateTime.UtcNow));
        Assert.Equal("+963944123456", agency.GetSocialLinks()[AgencySocialNetwork.WhatsApp]);
    }

    private static List<AgencyWorkingDay> Week(Action<List<AgencyWorkingDay>>? change = null)
    {
        var days = Enum.GetValues<DayOfWeek>()
            .Select(d => new AgencyWorkingDay(d, [new AgencyTimeRange("09:00", "17:00")]))
            .ToList();
        change?.Invoke(days);
        return days;
    }

    [Fact]
    public void WorkingHours_AcceptAFullWeek_WithClosedAndSplitDays_AndOrderSaturdayFirst()
    {
        var week = Week(d =>
        {
            d[(int)DayOfWeek.Friday] = new AgencyWorkingDay(DayOfWeek.Friday, []);
            d[(int)DayOfWeek.Thursday] = new AgencyWorkingDay(DayOfWeek.Thursday,
                [new AgencyTimeRange("09:00", "14:00"), new AgencyTimeRange("17:00", "24:00")]);
        });
        Assert.Null(AgencyWorkingHours.Validate(week));
        Assert.Null(AgencyWorkingHours.Validate(null));

        var agency = Agency.Create("Office", "office", Guid.NewGuid(), "SY", DateTime.UtcNow);
        agency.SetWorkingHours(week, DateTime.UtcNow);
        var stored = agency.GetWorkingHours()!;
        Assert.Equal(DayOfWeek.Saturday, stored[0].Day);
        Assert.Equal(DayOfWeek.Friday, stored[6].Day);
        Assert.Empty(stored[6].Ranges);
        Assert.Equal("24:00", stored[5].Ranges[1].Closes);
    }

    public static TheoryData<string> BadWeeks => new()
    {
        "six-days", "duplicate-day", "closes-before-opens", "overlap", "three-ranges", "bad-format", "opens-at-24", "null-day"
    };

    [Theory]
    [MemberData(nameof(BadWeeks))]
    public void WorkingHours_RefuseBrokenWeeks(string kind)
    {
        var week = Week(d =>
        {
            var monday = (int)DayOfWeek.Monday;
            switch (kind)
            {
                case "six-days": d.RemoveAt(0); break;
                case "duplicate-day": d[0] = d[1]; break;
                case "closes-before-opens": d[monday] = new(DayOfWeek.Monday, [new("17:00", "09:00")]); break;
                case "overlap": d[monday] = new(DayOfWeek.Monday, [new("09:00", "14:00"), new("13:00", "18:00")]); break;
                case "three-ranges": d[monday] = new(DayOfWeek.Monday, [new("08:00", "09:00"), new("10:00", "11:00"), new("12:00", "13:00")]); break;
                case "bad-format": d[monday] = new(DayOfWeek.Monday, [new("9:00", "14:00")]); break;
                case "opens-at-24": d[monday] = new(DayOfWeek.Monday, [new("24:00", "24:00")]); break;
                case "null-day": d[monday] = null!; break;
            }
        });

        Assert.NotNull(AgencyWorkingHours.Validate(week));
        var agency = Agency.Create("Office", "office", Guid.NewGuid(), "SY", DateTime.UtcNow);
        Assert.Throws<DomainException>(() => agency.SetWorkingHours(week, DateTime.UtcNow));
        Assert.Null(agency.GetWorkingHours());
    }

    [Theory]
    [InlineData(AgencyEventChannel.Website, true)]
    [InlineData(AgencyEventChannel.Instagram, true)]
    [InlineData(AgencyEventChannel.TikTok, true)]
    [InlineData(AgencyEventChannel.CopyLink, false)]
    public void SocialAndWebsiteClicks_AreContactClicks(AgencyEventChannel channel, bool valid)
    {
        Assert.Equal(valid, AgencyProfileEvent.IsValidCombination(AgencyProfileEventType.ContactClick, channel, AgencyEventSource.None));
        Assert.False(AgencyProfileEvent.IsValidCombination(AgencyProfileEventType.Share, AgencyEventChannel.Instagram, AgencyEventSource.None));
    }

    [Fact]
    public void LinksValidator_ReportsEachBadLink_AndDuplicates()
    {
        var validator = new SetAgencyContactLinksCommandValidator();
        var result = validator.Validate(new SetAgencyContactLinksCommand(Guid.NewGuid(), Guid.NewGuid(), "http://x.sy",
        [
            new AgencySocialLinkInput(AgencySocialNetwork.Facebook, "https://evil.example/x"),
            new AgencySocialLinkInput(AgencySocialNetwork.Facebook, "https://facebook.com/x"),
            new AgencySocialLinkInput((AgencySocialNetwork)99, "x"),
        ]));

        var codes = result.Errors.Select(e => e.ErrorCode).ToList();
        Assert.Contains("AGENCY_WEBSITE_INVALID", codes);
        Assert.Contains("AGENCY_SOCIAL_DUPLICATE", codes);
        Assert.Contains("AGENCY_SOCIAL_INVALID", codes);
        Assert.Contains("AGENCY_SOCIAL_UNKNOWN", codes);
    }
}
