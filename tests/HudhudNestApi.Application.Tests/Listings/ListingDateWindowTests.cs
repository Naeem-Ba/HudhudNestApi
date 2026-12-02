using HudhudNestApi.Application.Properties;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.Properties.Validators;
using Xunit;

namespace HudhudNestApi.Application.Tests.Listings;

public sealed class ListingDateWindowTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("24h", 1)]
    [InlineData("7d", 7)]
    [InlineData("30d", 30)]
    [InlineData("90d", 90)]
    [InlineData("7D", 7)]
    public void Presets_ResolveToAWindowEndingNow(string preset, int days)
    {
        var window = ListingDateWindow.Resolve(new PropertyFilterDto { DatePreset = preset }, Now);

        Assert.Equal(Now - TimeSpan.FromDays(days), window!.Value.From);
        Assert.Null(window.Value.ToExclusive);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("all")]
    public void All_MeansNoFilter(string? preset)
        => Assert.Null(ListingDateWindow.Resolve(new PropertyFilterDto { DatePreset = preset }, Now));

    [Fact]
    public void Custom_KeepsBothEdges_AndTreatsUnspecifiedKindAsUtc()
    {
        var from = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var to = new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc);

        var window = ListingDateWindow.Resolve(new PropertyFilterDto { DatePreset = "custom", DateFrom = from, DateTo = to }, Now)!.Value;

        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), window.From);
        Assert.Equal(to, window.ToExclusive);
    }

    [Fact]
    public void LocalTimes_AreConvertedToUtc()
    {
        var local = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Local);
        Assert.Equal(local.ToUniversalTime(), ListingDateWindow.ToUtc(local));
    }

    [Theory]
    [InlineData("published", "published")]
    [InlineData("PUBLISHED", "published")]
    [InlineData("activity", "activity")]
    [InlineData(null, "activity")]
    [InlineData("renewed", "activity")]
    public void Basis_DefaultsToActivity(string? input, string expected)
        => Assert.Equal(expected, ListingDateWindow.NormalizeBasis(input));

    [Theory]
    [InlineData("bogus", null, null, null)]
    [InlineData("custom", null, null, null)]
    [InlineData("7d", "2026-11-01", null, null)]
    [InlineData("custom", "2026-11-08", "2026-11-01", null)]
    [InlineData("custom", "2026-11-01", "2026-11-01", null)]
    [InlineData("custom", "2024-01-01", "2026-01-01", null)]
    [InlineData("7d", null, null, "renewed")]
    public void InvalidCombinations_AreRejected(string preset, string? from, string? to, string? basis)
    {
        var filter = new PropertyFilterDto
        {
            DatePreset = preset,
            DateFrom = from is null ? null : DateTime.Parse(from, null, System.Globalization.DateTimeStyles.AdjustToUniversal),
            DateTo = to is null ? null : DateTime.Parse(to, null, System.Globalization.DateTimeStyles.AdjustToUniversal),
            DateBasis = basis
        };

        Assert.NotNull(ListingDateWindow.Validate(filter));
        Assert.False(new PropertyFilterDtoValidator().Validate(filter).IsValid);
    }

    [Theory]
    [InlineData("7d", null, null, "published")]
    [InlineData("custom", "2026-11-01", "2026-11-08", "activity")]
    [InlineData("custom", "2026-11-01", null, null)]
    [InlineData("custom", null, "2026-11-08", null)]
    [InlineData(null, null, null, null)]
    public void ValidCombinations_Pass(string? preset, string? from, string? to, string? basis)
    {
        var filter = new PropertyFilterDto
        {
            DatePreset = preset,
            DateFrom = from is null ? null : DateTime.Parse(from, null, System.Globalization.DateTimeStyles.AdjustToUniversal),
            DateTo = to is null ? null : DateTime.Parse(to, null, System.Globalization.DateTimeStyles.AdjustToUniversal),
            DateBasis = basis
        };

        Assert.Null(ListingDateWindow.Validate(filter));
        Assert.True(new PropertyFilterDtoValidator().Validate(filter).IsValid);
    }

    [Fact]
    public void SortByDate_IsAccepted_AndLegacyValuesStillAre()
    {
        var validator = new PropertyFilterDtoValidator();
        foreach (var sort in new[] { "Date", "date", "CreatedAt", "Area" })
            Assert.True(validator.Validate(new PropertyFilterDto { SortBy = sort }).IsValid, sort);
    }
}
