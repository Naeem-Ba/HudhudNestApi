using HudhudNestApi.Application.Listings.Offices;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Tests.Agencies;

public sealed class ListingBranchRulesTests
{
    private static Property NewListing() => Property.Create("Title", "Description", Guid.NewGuid(), ListingType.ForSale);

    [Fact]
    public void A_listing_without_an_office_cannot_have_a_branch()
        => Assert.Throws<DomainException>(() => NewListing().SetBranch(Guid.NewGuid()));

    [Fact]
    public void A_branch_can_be_set_and_cleared_on_an_office_listing()
    {
        var listing = NewListing();
        listing.SetAgency(Guid.NewGuid());
        var branch = Guid.NewGuid();

        listing.SetBranch(branch);
        Assert.Equal(branch, listing.AgencyBranchId);

        listing.SetBranch(Guid.Empty);
        Assert.Null(listing.AgencyBranchId);
    }

    [Fact]
    public void Changing_or_clearing_the_office_clears_the_branch()
    {
        var listing = NewListing();
        var office = Guid.NewGuid();
        listing.SetAgency(office);
        listing.SetBranch(Guid.NewGuid());

        listing.SetAgency(office);
        Assert.NotNull(listing.AgencyBranchId);

        listing.SetAgency(Guid.NewGuid());
        Assert.Null(listing.AgencyBranchId);

        listing.SetBranch(Guid.NewGuid());
        listing.SetAgency(null);
        Assert.Null(listing.AgencyBranchId);
    }

    [Fact]
    public async Task An_empty_or_missing_office_is_refused_before_any_lookup()
    {
        var agencies = new Moq.Mock<HudhudNestApi.Application.Agencies.Interfaces.IAgencyRepository>(Moq.MockBehavior.Strict);
        var ex = await Assert.ThrowsAsync<HudhudNestApi.Application.Common.Exceptions.ValidationException>(
            () => ListingBranchRule.EnsureBranchOfAsync(agencies.Object, null, Guid.NewGuid(), default));
        Assert.Equal(ListingOfficeCodes.BranchInvalid, ex.ErrorCodes["AgencyBranchId"][0]);

        await Assert.ThrowsAsync<HudhudNestApi.Application.Common.Exceptions.ValidationException>(
            () => ListingBranchRule.EnsureBranchOfAsync(agencies.Object, Guid.NewGuid(), Guid.Empty, default));
    }
}
