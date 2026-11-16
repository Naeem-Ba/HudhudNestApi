using HudhudNestApi.Application.Agencies.Analytics;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Application.Tests.Agencies;

public sealed class AgencyAnalyticsTests
{
    [Theory]
    [InlineData(AgencyProfileEventType.ProfileView, AgencyEventChannel.None, AgencyEventSource.Qr, true)]
    [InlineData(AgencyProfileEventType.ProfileView, AgencyEventChannel.None, AgencyEventSource.None, false)]
    [InlineData(AgencyProfileEventType.ProfileView, AgencyEventChannel.Phone, AgencyEventSource.Direct, false)]
    [InlineData(AgencyProfileEventType.QrScan, AgencyEventChannel.None, AgencyEventSource.Qr, true)]
    [InlineData(AgencyProfileEventType.QrScan, AgencyEventChannel.None, AgencyEventSource.Direct, false)]
    [InlineData(AgencyProfileEventType.ContactClick, AgencyEventChannel.WhatsApp, AgencyEventSource.None, true)]
    [InlineData(AgencyProfileEventType.ContactClick, AgencyEventChannel.CopyLink, AgencyEventSource.None, false)]
    [InlineData(AgencyProfileEventType.ContactClick, AgencyEventChannel.None, AgencyEventSource.None, false)]
    [InlineData(AgencyProfileEventType.ListingClick, AgencyEventChannel.None, AgencyEventSource.None, true)]
    [InlineData(AgencyProfileEventType.Share, AgencyEventChannel.NativeShare, AgencyEventSource.None, true)]
    [InlineData(AgencyProfileEventType.Share, AgencyEventChannel.Email, AgencyEventSource.None, false)]
    [InlineData((AgencyProfileEventType)99, AgencyEventChannel.None, AgencyEventSource.None, false)]
    public void Only_meaningful_event_combinations_are_accepted(
        AgencyProfileEventType type, AgencyEventChannel channel, AgencyEventSource source, bool valid)
        => Assert.Equal(valid, AgencyProfileEvent.IsValidCombination(type, channel, source));

    [Fact]
    public void The_client_cannot_send_a_qr_scan()
    {
        var audience = new AudienceContext(null, false, null, null, false, false);
        var result = new RecordAgencyProfileEventCommandValidator().Validate(new RecordAgencyProfileEventCommand(
            Guid.NewGuid(), AgencyProfileEventType.QrScan, AgencyEventChannel.None, AgencyEventSource.Qr, audience));
        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(30, true)]
    [InlineData(90, true)]
    [InlineData(0, false)]
    [InlineData(365, false)]
    public void Stats_range_is_7_30_or_90_days(int days, bool valid)
        => Assert.Equal(valid, new GetAgencyStatsQueryValidator().Validate(new GetAgencyStatsQuery(Guid.NewGuid(), Guid.NewGuid(), days)).IsValid);

    [Fact]
    public void New_qr_codes_are_valid_and_differ()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => GetOrCreateAgencyQrCodeCommandHandler.NewCode()).ToList();
        Assert.All(codes, c => Assert.True(Agency.IsValidQrCode(c), c));
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("ABCDEFGH")]
    [InlineData("0o1lijkm")]
    [InlineData(null)]
    public void Qr_codes_with_look_alike_or_wrong_characters_are_invalid(string? code)
        => Assert.False(Agency.IsValidQrCode(code));

    [Fact]
    public void Stats_fill_every_day_and_group_channels_and_sources()
    {
        var to = new DateOnly(2026, 11, 16);
        var from = to.AddDays(-6);
        var rows = new List<AgencyDailyStatRow>
        {
            new(to, AgencyProfileEventType.ProfileView, AgencyEventChannel.None, AgencyEventSource.Qr, 3),
            new(to, AgencyProfileEventType.ProfileView, AgencyEventChannel.None, AgencyEventSource.Directory, 1),
            new(from, AgencyProfileEventType.ProfileView, AgencyEventChannel.None, AgencyEventSource.Qr, 2),
            new(from, AgencyProfileEventType.QrScan, AgencyEventChannel.None, AgencyEventSource.Qr, 4),
            new(to, AgencyProfileEventType.ContactClick, AgencyEventChannel.Phone, AgencyEventSource.None, 1),
            new(to, AgencyProfileEventType.ContactClick, AgencyEventChannel.WhatsApp, AgencyEventSource.None, 5),
            new(to, AgencyProfileEventType.Share, AgencyEventChannel.CopyLink, AgencyEventSource.None, 1),
        };

        var stats = GetAgencyStatsQueryHandler.Build(7, from, to, rows, 9);

        Assert.Equal(new AgencyStatsTotalsDto(6, 4, 6, 0, 1), stats.Totals);
        Assert.Equal(9, stats.UniqueVisitors);
        Assert.Equal(7, stats.Daily.Count);
        Assert.Equal(from, stats.Daily[0].Day);
        Assert.Equal(2, stats.Daily[0].ProfileViews);
        Assert.Equal(4, stats.Daily[0].QrScans);
        Assert.Equal(0, stats.Daily[3].ProfileViews);
        Assert.Equal(4, stats.Daily[6].ProfileViews);
        Assert.Equal(AgencyEventChannel.WhatsApp, stats.Contacts[0].Channel);
        Assert.Equal(AgencyEventSource.Qr, stats.ViewSources[0].Source);
        Assert.Equal(5, stats.ViewSources[0].Count);
    }

    [Fact]
    public void An_event_needs_a_full_viewer_hash()
        => Assert.Throws<DomainException>(() => AgencyProfileEvent.Create(
            Guid.NewGuid(), AgencyProfileEventType.ListingClick, AgencyEventChannel.None, AgencyEventSource.None, "short", 1, DateTime.UtcNow));
}
