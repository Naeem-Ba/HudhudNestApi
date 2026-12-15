using HudhudNestApi.Application.Listings.Map;
using HudhudNestApi.Application.Listings.Mappers;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Users.Entities;
using Xunit;

namespace HudhudNestApi.Application.Tests.Listings;

public sealed class LocationPrivacyTests
{
    [Theory]
    [InlineData(33.51384, 33.5125)]
    [InlineData(33.51001, 33.5125)]
    [InlineData(33.50999, 33.5075)]
    [InlineData(-0.0001, -0.0025)]
    public void Approximate_snaps_to_the_cell_centre(double input, double expected) =>
        Assert.Equal((decimal)expected, LocationPrivacy.Approximate((decimal)input));

    [Fact]
    public void Two_points_in_one_cell_look_the_same() =>
        Assert.Equal(LocationPrivacy.Approximate(36.2011m), LocationPrivacy.Approximate(36.2049m));

    private static Property Listing(bool hide, bool office = true, UserAccount? owner = null)
    {
        var p = Property.Create("Flat", "A long enough description", Guid.NewGuid(), ListingType.ForRent, currencyCode: "USD");
        p.Street = "Baghdad Street 12";
        p.Latitude = 33.51384m;
        p.Longitude = 36.29128m;
        p.HideExactLocation = hide;
        // S-10: an office listing decides through HideExactLocation; an individual's listing is always approximate in public.
        if (office) p.SetAgency(Guid.NewGuid());
        if (owner is not null) p.Owner = owner;
        return p;
    }

    private static UserAccount User(string first, string last, string? display = null)
    {
        var u = UserAccount.Create(Guid.NewGuid(), first, last, DateTime.UtcNow);
        if (display is not null) u.UpdateProfile(first, last, display, DateTime.UtcNow);
        return u;
    }

    [Fact]
    public void Public_view_of_a_hidden_spot_is_approximate_and_has_no_street()
    {
        var dto = PropertyMapper.ToDto(Listing(hide: true));
        Assert.True(dto.IsLocationApproximate);
        Assert.Equal(33.5125m, dto.Latitude);
        Assert.Equal(36.2925m, dto.Longitude);
        Assert.Equal(string.Empty, dto.Street);
        Assert.Null(dto.HideExactLocation);
    }

    [Fact]
    public void Owner_view_keeps_the_exact_pin_and_shows_the_choice()
    {
        var dto = PropertyMapper.ToDto(Listing(hide: true), revealExactLocation: true);
        Assert.False(dto.IsLocationApproximate);
        Assert.Equal(33.51384m, dto.Latitude);
        Assert.Equal("Baghdad Street 12", dto.Street);
        Assert.True(dto.HideExactLocation);
    }

    [Fact]
    public void Office_listings_that_do_not_hide_are_unchanged()
    {
        var dto = PropertyMapper.ToDto(Listing(hide: false, office: true));
        Assert.False(dto.IsLocationApproximate);
        Assert.Equal(33.51384m, dto.Latitude);
        Assert.Equal("Baghdad Street 12", dto.Street);
    }

    [Fact]
    public void Individual_listing_without_hide_flag_is_approximate_in_public_json()
    {
        var dto = PropertyMapper.ToDto(Listing(hide: false, office: false));
        Assert.True(dto.IsLocationApproximate);
        Assert.Equal(33.5125m, dto.Latitude);
        Assert.Equal(36.2925m, dto.Longitude);
        Assert.Equal(string.Empty, dto.Street);
        Assert.Null(dto.HideExactLocation);
    }

    [Fact]
    public void Individual_listing_owner_view_keeps_exact_pin_and_the_choice()
    {
        var dto = PropertyMapper.ToDto(Listing(hide: false, office: false), revealExactLocation: true);
        Assert.False(dto.IsLocationApproximate);
        Assert.Equal(33.51384m, dto.Latitude);
        Assert.Equal("Baghdad Street 12", dto.Street);
        Assert.False(dto.HideExactLocation);
    }

    [Fact]
    public void Office_listing_with_hide_is_approximate_in_public_json()
    {
        var dto = PropertyMapper.ToDto(Listing(hide: true, office: true));
        Assert.True(dto.IsLocationApproximate);
        Assert.Equal(33.5125m, dto.Latitude);
    }

    [Fact]
    public void Public_json_never_contains_the_exact_coordinates_of_an_individual_listing()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(PropertyMapper.ToDto(Listing(hide: false, office: false)));
        Assert.DoesNotContain("33.51384", json);
        Assert.DoesNotContain("36.29128", json);
        Assert.DoesNotContain("Baghdad Street 12", json);
    }

    [Fact]
    public void Public_owner_name_is_the_display_name_or_first_name_plus_initial()
    {
        var withDisplay = PropertyMapper.ToDto(Listing(false, true, User("Ahmad", "Mansour", "Abu Ahmad")));
        Assert.Equal("Abu Ahmad", withDisplay.OwnerName);

        var noDisplay = PropertyMapper.ToDto(Listing(false, true, User("Ahmad", "Mansour")));
        Assert.Equal("Ahmad M.", noDisplay.OwnerName);
        Assert.DoesNotContain("Mansour", noDisplay.OwnerName);
    }

    [Fact]
    public void Owner_view_keeps_the_full_name()
    {
        var dto = PropertyMapper.ToDto(Listing(false, true, User("Ahmad", "Mansour")), revealExactLocation: true);
        Assert.Equal("Ahmad Mansour", dto.OwnerName);
    }

    [Fact]
    public void Public_name_invents_nothing_when_names_are_missing()
    {
        Assert.Equal(string.Empty, PropertyMapper.ToDto(Listing(false, true)).OwnerName);
        var u = User("Ahmad", "Mansour");
        Assert.Equal("Ahmad M.", u.GetPublicName());
    }

    [Theory]
    [InlineData(1, 45)]
    [InlineData(10, 0.087890625)]
    public void Cluster_cell_shrinks_with_zoom(int zoom, double degrees) =>
        Assert.Equal((decimal)degrees, GetMapListingsQuery.CellDegrees(zoom));

    [Fact]
    public void Map_box_must_be_valid()
    {
        var v = new GetMapListingsQueryValidator();
        Assert.True(v.Validate(new GetMapListingsQuery(33, 36, 34, 37, 10, null, null, null)).IsValid);
        Assert.False(v.Validate(new GetMapListingsQuery(34, 36, 33, 37, 10, null, null, null)).IsValid);
        Assert.False(v.Validate(new GetMapListingsQuery(33, 36, 34, 37, 0, null, null, null)).IsValid);
        Assert.False(v.Validate(new GetMapListingsQuery(-95, 36, 34, 37, 5, null, null, null)).IsValid);
    }
}
