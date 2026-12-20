using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.ShortStay.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.TestInfrastructure;

/// <summary>
/// Rows for tests that need a short-stay listing next to a sale/rent one. Test data only: nothing here is a real user's.
/// </summary>
public static class ShortStaySeed
{
    /// <summary>
    /// A short stay with one bookable room type and a pin on the map, published unless told otherwise.
    /// <paramref name="forcedId"/> lets a test give it the very id a property already has, to prove the two id spaces never mix.
    /// </summary>
    public static async Task<Guid> SeedListingAsync(
        IServiceProvider services, Guid ownerId, string title = "Short stay (test)", bool published = true,
        decimal pricePerNight = 50m, Guid? forcedId = null)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var type = await db.AccommodationTypes.FirstOrDefaultAsync();
        if (type is null)
        {
            type = AccommodationType.Create($"test-{Guid.NewGuid():N}"[..20], "شقة", "Apartment", "Residential", null, 1);
            db.AccommodationTypes.Add(type);
            await db.SaveChangesAsync();
        }

        var listing = ShortStayListing.Create(
            ownerId, type.Id, title, "A listing created by an automated test.",
            capacity: 4, bedrooms: 2, bathrooms: 1, new TimeOnly(14, 0), new TimeOnly(11, 0), 33.5m, 36.3m);
        if (forcedId is { } id)
            SetId(listing, id);

        listing.UpdateLocation(33.5m, 36.3m, null, null, null, "Damascus", LocationVisibility.Approximate);
        var roomType = new RoomType { ShortStayListing = listing, Name = "Standard", BasePricePerNight = pricePerNight };
        db.ShortStayListings.Add(listing);
        db.Add(roomType);
        db.Add(new AccommodationUnit { RoomType = roomType, Label = "A1" });
        db.ShortStayListingPhotos.Add(new ShortStayListingPhoto
        {
            ShortStayListing = listing,
            Url = "https://example.test/stay.jpg",
            PublicId = "test/stay",
            IsMain = true
        });
        await db.SaveChangesAsync();

        if (published)
        {
            listing.Publish();
            await db.SaveChangesAsync();
        }

        return listing.Id;
    }

    /// <summary>A published sale listing, optionally with a chosen id (see <see cref="SeedListingAsync"/>).</summary>
    public static async Task<Guid> SeedPropertyAsync(IServiceProvider services, Guid ownerId, Guid? forcedId = null)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var property = Property.Create($"Property {Guid.NewGuid():N}", "A listing created by an automated test.", ownerId, ListingType.ForSale);
        if (forcedId is { } id)
            SetId(property, id);

        db.Properties.Add(property);
        await db.SaveChangesAsync();
        return property.Id;
    }

    public static async Task SetPublishedAsync(IServiceProvider services, Guid listingId, bool published)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var listing = await db.ShortStayListings.Include(l => l.RoomTypes).SingleAsync(l => l.Id == listingId);
        if (published)
            listing.Publish();
        else
            listing.Unpublish();
        await db.SaveChangesAsync();
    }

    public static async Task SoftDeleteAsync(IServiceProvider services, Guid listingId, Guid byUserId)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var listing = await db.ShortStayListings.SingleAsync(l => l.Id == listingId);
        listing.MarkAsDeleted(byUserId);
        await db.SaveChangesAsync();
    }

    private static void SetId(BaseEntity entity, Guid id)
        => typeof(BaseEntity).GetProperty(nameof(BaseEntity.Id), BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(entity, id);
}
