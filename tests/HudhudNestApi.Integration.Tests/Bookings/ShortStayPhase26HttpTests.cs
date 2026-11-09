using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Messaging;

namespace HudhudNestApi.Integration.Tests.Bookings;

/// <summary>
/// QA Phase 26 fixes over real HTTP and PostgreSQL: a guest cannot hold two open requests on the same dates of
/// one unit (P26-D04a), a stay may not start years ahead (P26-D04b) and babies have a ceiling (P26-D04c); an
/// address in Arabic, IDN or emoji gets the usual invalid-email answer instead of Identity's raw sentence (P26-D06).
/// </summary>
[Trait("Feature", "ShortStay")]
public sealed class ShortStayPhase26HttpTests : IClassFixture<MessagingApiTestFactory>, IAsyncLifetime
{
    private readonly MessagingApiTestFactory _factory;

    public ShortStayPhase26HttpTests(MessagingApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private sealed record Seeded(Guid ListingId, Guid RoomTypeId, Guid UnitId);

    private static string D(int daysFromToday) => DateTime.UtcNow.Date.AddDays(daysFromToday).ToString("yyyy-MM-dd");

    private async Task<Seeded> SeedPublishedListingAsync(Guid ownerId, string? city = null, bool instant = false)
    {
        return await _factory.InScopeAsync(async services =>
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
                ownerId, type.Id, "شقة مفروشة قرب المدينة القديمة", "وصف كافٍ للإعلان يشرح المكان والخدمات",
                capacity: 4, bedrooms: 2, bathrooms: 1,
                new TimeOnly(14, 0), new TimeOnly(11, 0), 33.5m, 36.3m);
            var roomType = new RoomType { ShortStayListing = listing, Name = "Standard", BasePricePerNight = 50m };
            var unit = new AccommodationUnit { RoomType = roomType, Label = "A1" };
            db.ShortStayListings.Add(listing);
            db.Add(roomType);
            db.Add(unit);
            await db.SaveChangesAsync();
            db.Entry(listing).Property(nameof(ShortStayListing.City)).CurrentValue = city ?? "دمشق";
            listing.Publish();
            await db.SaveChangesAsync();
            return new Seeded(listing.Id, roomType.Id, unit.Id);
        });
    }

    private static object BookingBody(Guid unitId, int from, int to) => new
    {
        unitId,
        checkIn = D(from),
        checkOut = D(to),
        adults = 2,
        children = 0,
        infants = 0,
        paymentMethod = "PayOnArrival",
        houseRulesAccepted = true
    };

    [Fact(DisplayName = "P26-D04a: a second open request from the same guest on overlapping dates is refused with BOOKING_DUPLICATE_OPEN")]
    public async Task DuplicateOpenRequest_IsRefused_ButAnotherGuestMayAsk()
    {
        var host = await _factory.SeedUserAsync("host26");
        var guest = await _factory.SeedUserAsync("guest26a");
        var other = await _factory.SeedUserAsync("guest26b");
        var seeded = await SeedPublishedListingAsync(host.Id);

        var first = await _factory.AuthedClient(guest.AccessToken).PostAsJsonAsync("/api/short-stay/bookings", BookingBody(seeded.UnitId, 10, 13));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var again = await _factory.AuthedClient(guest.AccessToken).PostAsJsonAsync("/api/short-stay/bookings", BookingBody(seeded.UnitId, 11, 14));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var json = JsonDocument.Parse(await again.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("BOOKING_DUPLICATE_OPEN", json.GetProperty("code").GetString());

        // Non-overlapping dates for the same guest are a different stay.
        var later = await _factory.AuthedClient(guest.AccessToken).PostAsJsonAsync("/api/short-stay/bookings", BookingBody(seeded.UnitId, 20, 22));
        Assert.Equal(HttpStatusCode.Created, later.StatusCode);

        // Another guest asking for the same dates is still allowed: a pending request does not hold the dates.
        var rival = await _factory.AuthedClient(other.AccessToken).PostAsJsonAsync("/api/short-stay/bookings", BookingBody(seeded.UnitId, 10, 13));
        Assert.Equal(HttpStatusCode.Created, rival.StatusCode);
    }

    [Fact(DisplayName = "P26-D04b/c: a stay in the year 2100 and six babies are refused")]
    public async Task FarFutureStays_AndTooManyInfants_AreRefused()
    {
        var host = await _factory.SeedUserAsync("host26c");
        var guest = await _factory.SeedUserAsync("guest26c");
        var seeded = await SeedPublishedListingAsync(host.Id);
        var client = _factory.AuthedClient(guest.AccessToken);

        var far = await client.PostAsJsonAsync("/api/short-stay/bookings", new
        {
            unitId = seeded.UnitId,
            checkIn = "2100-01-01",
            checkOut = "2100-01-03",
            adults = 2,
            children = 0,
            infants = 0,
            paymentMethod = "PayOnArrival",
            houseRulesAccepted = true
        });
        Assert.True(far.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, far.StatusCode.ToString());

        var babies = await client.PostAsJsonAsync("/api/short-stay/bookings", new
        {
            unitId = seeded.UnitId,
            checkIn = D(10),
            checkOut = D(12),
            adults = 2,
            children = 0,
            infants = 6,
            paymentMethod = "PayOnArrival",
            houseRulesAccepted = true
        });
        Assert.True(babies.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, babies.StatusCode.ToString());
    }

    [Theory(DisplayName = "P26-D06: a non-ASCII email is refused with EMAIL_INVALID, not Identity's raw sentence")]
    [InlineData("مستخدم@example.com")]
    [InlineData("user@مثال.com")]
    public async Task NonAsciiEmail_GetsTheUsualInvalidEmailCode(string email)
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/auth/register", new
        {
            firstName = "Ali",
            lastName = "Nour",
            email,
            password = "SecurePass9!",
            privacyPolicyAccepted = true,
            privacyPolicyVersion = "2026-10-01",
            termsAccepted = true,
            termsVersion = "2026-10-01",
            consentSource = "Web"
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("EMAIL_INVALID", text);
        Assert.DoesNotContain("Username", text);
    }
}
