using HudhudNestApi.Application.Agencies.Branches;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.DTOs;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using Moq;

namespace HudhudNestApi.Application.Tests.Agencies;

public sealed class AgencyBranchTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    private static AgencyBranch Valid(decimal? lat = 33.5m, decimal? lng = 36.3m)
        => AgencyBranch.Create(Guid.NewGuid(), "  Main  ", 1, 2, 3, "  Street ", " +963 11 ", lat, lng, true, Now);

    [Fact]
    public void Create_TrimsText_AndRoundsCoordinatesToTheColumnPrecision()
    {
        var branch = AgencyBranch.Create(Guid.NewGuid(), "  Main  ", 1, 2, 3, "  Street ", " +963 11 ", 33.12345678m, 36.98765432m, true, Now);

        Assert.Equal("Main", branch.Name);
        Assert.Equal("Street", branch.Address);
        Assert.Equal("+963 11", branch.ContactPhone);
        Assert.Equal(33.123457m, branch.Latitude);
        Assert.Equal(36.987654m, branch.Longitude);
        Assert.True(branch.IsMain);
    }

    [Theory]
    [InlineData(33.5, null)]
    [InlineData(null, 36.3)]
    [InlineData(91.0, 36.3)]
    [InlineData(33.5, 181.0)]
    public void Create_RefusesAHalfOrOutOfRangePoint(double? lat, double? lng)
        => Assert.Throws<DomainException>(() => Valid((decimal?)lat, (decimal?)lng));

    [Fact]
    public void Create_RefusesEmptyName_MissingGovernorate_AndNeighborhoodWithoutDistrict()
    {
        Assert.Throws<DomainException>(() => AgencyBranch.Create(Guid.NewGuid(), " ", 1, null, null, null, null, null, null, false, Now));
        Assert.Throws<DomainException>(() => AgencyBranch.Create(Guid.NewGuid(), "x", 0, null, null, null, null, null, null, false, Now));
        Assert.Throws<DomainException>(() => AgencyBranch.Create(Guid.NewGuid(), "x", 1, null, 5, null, null, null, null, false, Now));
        Assert.Throws<DomainException>(() => AgencyBranch.Create(Guid.Empty, "x", 1, null, null, null, null, null, null, false, Now));
    }

    [Fact]
    public void Remove_IsSoft_AndDropsTheMainMark()
    {
        var branch = Valid();
        var actor = Guid.NewGuid();
        branch.Remove(actor, Now);

        Assert.True(branch.IsDeleted);
        Assert.False(branch.IsMain);
        Assert.Equal(actor, branch.DeletedByUserId);
        Assert.Equal(Now, branch.DeletedAt);
    }

    private static AgencyBranchInputValidator Validator()
    {
        var lookups = new Mock<ICommonLookupService>();
        lookups.Setup(l => l.GetGovernoratesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new StructuredLocationLookupDto(1, "دمشق", "Damascus")]);
        lookups.Setup(l => l.GetDistrictsAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new StructuredLocationLookupDto(10, "المزة", "Mezzeh")]);
        lookups.Setup(l => l.GetNeighborhoodsAsync(10, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new StructuredLocationLookupDto(100, "فيلات", "Villas")]);
        return new AgencyBranchInputValidator(lookups.Object);
    }

    [Fact]
    public async Task Validator_AcceptsAConsistentPlace_AndRefusesBrokenOnes()
    {
        var validator = Validator();
        Assert.True((await validator.ValidateAsync(new AgencyBranchInput("Main", 1, 10, 100, null, null, 33.5m, 36.3m))).IsValid);

        Assert.False((await validator.ValidateAsync(new AgencyBranchInput("Main", 1, 11, null, null, null, null, null))).IsValid);
        Assert.False((await validator.ValidateAsync(new AgencyBranchInput("Main", 1, 10, 101, null, null, null, null))).IsValid);
        Assert.False((await validator.ValidateAsync(new AgencyBranchInput("Main", 2, null, null, null, null, null, null))).IsValid);
        Assert.False((await validator.ValidateAsync(new AgencyBranchInput("Main", 1, null, null, null, null, 33.5m, null))).IsValid);
        Assert.False((await validator.ValidateAsync(new AgencyBranchInput("Main", 1, null, null, null, "call me", null, null))).IsValid);
        Assert.False((await validator.ValidateAsync(new AgencyBranchInput(new string('x', 101), 1, null, null, null, null, null, null))).IsValid);
    }
}
