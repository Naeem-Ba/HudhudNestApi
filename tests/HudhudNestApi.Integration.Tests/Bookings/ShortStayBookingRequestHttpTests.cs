using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.ShortStay.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.AppUpdates;
using HudhudNestApi.Integration.Tests.Messaging;

namespace HudhudNestApi.Integration.Tests.Bookings;

/// <summary>Probe + regression tests for what a host sees of a short-stay booking request.</summary>
[Trait("Feature", "ShortStay")]
public sealed class ShortStayBookingRequestHttpTests : IClassFixture<MessagingApiTestFactory>, IAsyncLifetime
{
    private readonly MessagingApiTestFactory _factory;

    public ShortStayBookingRequestHttpTests(MessagingApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static string D(int daysFromToday) => DateTime.UtcNow.Date.AddDays(daysFromToday).ToString("yyyy-MM-dd");

    private async Task<(Guid ListingId, Guid UnitId)> SeedAsync(
        Guid ownerId, bool instant = false, LocationVisibility visibility = LocationVisibility.Approximate, Guid? agencyId = null, bool publish = true)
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
                capacity: 6, bedrooms: 2, bathrooms: 1,
                new TimeOnly(14, 0), new TimeOnly(11, 0), 33.5m, 36.3m);
            var roomType = new RoomType { ShortStayListing = listing, Name = "Standard", BasePricePerNight = 50m };
            var unit = new AccommodationUnit { RoomType = roomType, Label = "A1" };
            db.ShortStayListings.Add(listing);
            db.Add(roomType);
            db.Add(unit);
            await db.SaveChangesAsync();
            var governorate = Governorate.Create($"دمشق-{Guid.NewGuid():N}"[..12], $"Damascus-{Guid.NewGuid():N}"[..14], "SY");
            db.Governorates.Add(governorate);
            await db.SaveChangesAsync();
            listing.UpdateLocation(33.5m, 36.3m, governorate.Id, null, null, governorate.NameAr, visibility);
            if (agencyId is { } office) listing.SetAgency(office);
            if (publish) listing.Publish();
            await db.SaveChangesAsync();
            return (listing.Id, unit.Id);
        });
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    [Theory(DisplayName = "Guest count: the numbers the guest chose come back unchanged on both lists")]
    [InlineData(1, 0, 0)]
    [InlineData(4, 0, 0)]
    [InlineData(3, 2, 1)]
    public async Task GuestCount_RoundTrips(int adults, int children, int infants)
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var (_, unitId) = await SeedAsync(host.Id);

        var created = await _factory.AuthedClient(guest.AccessToken).PostAsJsonAsync("/api/short-stay/bookings", new
        {
            unitId,
            checkIn = D(30),
            checkOut = D(32),
            adults,
            children,
            infants,
            paymentMethod = "PayOnArrival",
            houseRulesAccepted = true
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await ReadJson(created);
        Assert.Equal(adults, body.GetProperty("adults").GetInt32());

        foreach (var (client, path) in new[]
                 {
                     (_factory.AuthedClient(host.AccessToken), "/api/short-stay/bookings/host-requests"),
                     (_factory.AuthedClient(guest.AccessToken), "/api/short-stay/bookings/mine")
                 })
        {
            var list = await ReadJson(await client.GetAsync(path));
            var row = list.EnumerateArray().Single();
            Assert.Equal(adults, row.GetProperty("adults").GetInt32());
            Assert.Equal(children, row.GetProperty("children").GetInt32());
            Assert.Equal(infants, row.GetProperty("infants").GetInt32());
        }
    }

    private async Task<JsonElement> CreateBookingAsync(SeededUser guest, Guid unitId, int adults = 2)
    {
        var created = await _factory.AuthedClient(guest.AccessToken).PostAsJsonAsync("/api/short-stay/bookings", new
        {
            unitId,
            checkIn = D(30),
            checkOut = D(32),
            adults,
            children = 0,
            infants = 0,
            paymentMethod = "PayOnArrival",
            houseRulesAccepted = true
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return await ReadJson(created);
    }

    // ── address ──────────────────────────────────────────────────────────

    [Fact(DisplayName = "Address: a booking carries the listing's own place data, the host always, the guest per the listing's visibility")]
    public async Task Booking_CarriesThePlaceOfTheListing()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var (listingId, unitId) = await SeedAsync(host.Id, visibility: LocationVisibility.Approximate);
        await CreateBookingAsync(guest, unitId);

        var hostRow = (await ReadJson(await _factory.AuthedClient(host.AccessToken).GetAsync("/api/short-stay/bookings/host-requests")))
            .EnumerateArray().Single();
        Assert.NotEqual(JsonValueKind.Null, hostRow.GetProperty("governorateId").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(hostRow.GetProperty("city").GetString()));
        Assert.Equal(listingId, hostRow.GetProperty("shortStayListingId").GetGuid());
        Assert.True(hostRow.GetProperty("listingIsPublished").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(hostRow.GetProperty("guestName").GetString()));
        // The title stays: it is the listing's, shown where the listing is meant.
        Assert.Equal("شقة مفروشة قرب المدينة القديمة", hostRow.GetProperty("listingTitle").GetString());

        var guestRow = (await ReadJson(await _factory.AuthedClient(guest.AccessToken).GetAsync("/api/short-stay/bookings/mine")))
            .EnumerateArray().Single();
        Assert.Equal(hostRow.GetProperty("governorateId").GetInt32(), guestRow.GetProperty("governorateId").GetInt32());
        Assert.Equal(JsonValueKind.Null, guestRow.GetProperty("guestName").ValueKind);
    }

    [Fact(DisplayName = "Address: the booking says when its listing is no longer public")]
    public async Task Booking_SaysWhenTheListingIsUnpublished()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var (listingId, unitId) = await SeedAsync(host.Id);
        await CreateBookingAsync(guest, unitId);

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var listing = await db.ShortStayListings.SingleAsync(l => l.Id == listingId);
            listing.Unpublish();
            await db.SaveChangesAsync();
        });

        var row = (await ReadJson(await _factory.AuthedClient(guest.AccessToken).GetAsync("/api/short-stay/bookings/mine")))
            .EnumerateArray().Single();
        Assert.False(row.GetProperty("listingIsPublished").GetBoolean());
    }

    // ── messaging ────────────────────────────────────────────────────────

    [Fact(DisplayName = "Booking thread: guest and host talk, the other side is notified and sees it unread, a stranger gets 404")]
    public async Task BookingThread_IsLimitedToGuestAndHost()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var stranger = await _factory.SeedUserAsync("stranger");
        var (_, unitId) = await SeedAsync(host.Id);
        var booking = await CreateBookingAsync(guest, unitId);
        var bookingId = booking.GetProperty("id").GetGuid();
        var url = $"/api/short-stay/bookings/{bookingId}/messages";

        var guestClient = _factory.AuthedClient(guest.AccessToken);
        var hostClient = _factory.AuthedClient(host.AccessToken);
        var strangerClient = _factory.AuthedClient(stranger.AccessToken);

        // Guest writes.
        var sent = await guestClient.PostAsJsonAsync(url, new { body = "  هل الشقة قريبة من المواصلات؟  " });
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        var sentBody = await ReadJson(sent);
        Assert.Equal("هل الشقة قريبة من المواصلات؟", sentBody.GetProperty("body").GetString());
        Assert.True(sentBody.GetProperty("mine").GetBoolean());

        // The host is told, once, and the list shows it unread.
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var notes = await db.Notifications.AsNoTracking()
                .Where(n => n.RecipientId == host.Id && n.Type == NotificationType.ShortStayBookingMessage).ToListAsync();
            Assert.Single(notes);
            Assert.Equal(bookingId, notes[0].RelatedEntityId);
        });
        var hostRow = (await ReadJson(await hostClient.GetAsync("/api/short-stay/bookings/host-requests"))).EnumerateArray().Single();
        Assert.Equal(1, hostRow.GetProperty("unreadMessageCount").GetInt32());

        // A second message right after does not raise a second notification (coalesced).
        Assert.Equal(HttpStatusCode.Created, (await guestClient.PostAsJsonAsync(url, new { body = "وهل يوجد موقف سيارة؟" })).StatusCode);
        await _factory.InScopeAsync(async services =>
            Assert.Equal(1, await services.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
                .CountAsync(n => n.RecipientId == host.Id && n.Type == NotificationType.ShortStayBookingMessage)));

        // The host opens the thread: sees both, names the guest, and the unread count drops to 0.
        var thread = await ReadJson(await hostClient.GetAsync(url));
        Assert.Equal(2, thread.GetProperty("messages").GetArrayLength());
        Assert.Equal("Guest", thread.GetProperty("otherPartyRole").GetString());
        Assert.False(thread.GetProperty("messages")[0].GetProperty("mine").GetBoolean());
        var after = (await ReadJson(await hostClient.GetAsync("/api/short-stay/bookings/host-requests"))).EnumerateArray().Single();
        Assert.Equal(0, after.GetProperty("unreadMessageCount").GetInt32());

        // Host replies; the guest is notified and sees it.
        Assert.Equal(HttpStatusCode.Created, (await hostClient.PostAsJsonAsync(url, new { body = "نعم، على بعد خمس دقائق." })).StatusCode);
        var mine = (await ReadJson(await guestClient.GetAsync("/api/short-stay/bookings/mine"))).EnumerateArray().Single();
        Assert.Equal(1, mine.GetProperty("unreadMessageCount").GetInt32());

        // A stranger can neither read nor write, and cannot tell the booking exists.
        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.PostAsJsonAsync(url, new { body = "مرحبا" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.GetAsync($"/api/short-stay/bookings/{Guid.NewGuid()}/messages")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync(url)).StatusCode);

        // The first message of the thread was audited once.
        await _factory.InScopeAsync(async services =>
            Assert.Equal(1, await services.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
                .CountAsync(a => a.Action == "ShortStayBookingMessageThreadStarted" && a.UserId == guest.Id)));
    }

    [Fact(DisplayName = "Booking thread: empty and over-long messages are refused and nothing is stored")]
    public async Task BookingThread_RejectsEmptyAndTooLong()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var (_, unitId) = await SeedAsync(host.Id);
        var bookingId = (await CreateBookingAsync(guest, unitId)).GetProperty("id").GetGuid();
        var url = $"/api/short-stay/bookings/{bookingId}/messages";
        var client = _factory.AuthedClient(guest.AccessToken);

        Assert.True((int)(await client.PostAsJsonAsync(url, new { body = "   " })).StatusCode is >= 400 and < 500);
        Assert.True((int)(await client.PostAsJsonAsync(url, new { body = new string('أ', BookingMessage.MaxBodyLength + 1) })).StatusCode is >= 400 and < 500);

        await _factory.InScopeAsync(async services =>
            Assert.Equal(0, await services.GetRequiredService<AppDbContext>().ShortStayBookingMessages.CountAsync()));
    }

    [Fact(DisplayName = "Booking thread: a burst of messages is limited per booking")]
    public async Task BookingThread_LimitsBursts()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var (_, unitId) = await SeedAsync(host.Id);
        var bookingId = (await CreateBookingAsync(guest, unitId)).GetProperty("id").GetGuid();
        var client = _factory.AuthedClient(guest.AccessToken);

        HttpStatusCode last = HttpStatusCode.Created;
        for (var i = 0; i < HudhudNestApi.Application.Users.Messaging.MessagingLimits.MaxMessagesPerBurstWindow + 1; i++)
            last = (await client.PostAsJsonAsync($"/api/short-stay/bookings/{bookingId}/messages", new { body = $"رسالة {i}" })).StatusCode;

        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    // ── contact is counted apart from views ──────────────────────────────

    [Fact(DisplayName = "Stats: contacts, messages and booking requests are separate from views and from each other")]
    public async Task Stats_SeparateContactFromViews()
    {
        var host = await _factory.SeedUserAsync("host");
        var guestA = await _factory.SeedUserAsync("guesta");
        var guestB = await _factory.SeedUserAsync("guestb");
        var (listingId, unitId) = await SeedAsync(host.Id);

        var a = (await CreateBookingAsync(guestA, unitId)).GetProperty("id").GetGuid();
        await _factory.AuthedClient(guestA.AccessToken).PostAsJsonAsync($"/api/short-stay/bookings/{a}/messages", new { body = "أولى" });
        await _factory.AuthedClient(guestA.AccessToken).PostAsJsonAsync($"/api/short-stay/bookings/{a}/messages", new { body = "ثانية" });
        // The host's own reply is not contact.
        await _factory.AuthedClient(host.AccessToken).PostAsJsonAsync($"/api/short-stay/bookings/{a}/messages", new { body = "رد" });

        // Messages did not touch the view counter.
        await _factory.InScopeAsync(async services =>
            Assert.Null(await services.GetRequiredService<AppDbContext>().ListingViewCounters.AsNoTracking()
                .Where(c => c.ListingId == listingId).Select(c => (long?)c.ViewCount).FirstOrDefaultAsync()));

        var stats = await ReadJson(await _factory.AuthedClient(host.AccessToken).GetAsync("/api/listing-views/stats?scope=mine"));
        var item = stats.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("listingId").GetGuid() == listingId);
        Assert.Equal(0, item.GetProperty("totalViews").GetInt64());
        Assert.Equal(1, item.GetProperty("contacts").GetInt32());
        Assert.Equal(2, item.GetProperty("messages").GetInt32());
        Assert.Equal(1, item.GetProperty("bookingRequests").GetInt32());
        Assert.Equal(1, stats.GetProperty("totalContacts").GetInt32());
        _ = guestB;
    }

    [Fact(DisplayName = "Stats: sale/rent contacts count other people's messages only, per listing")]
    public async Task Stats_PropertyContacts()
    {
        var owner = await _factory.SeedUserAsync("owner");
        var visitor = await _factory.SeedUserAsync("visitor");
        var propertyId = await _factory.SeedPropertyAsync(owner.Id);

        var visitorClient = _factory.AuthedClient(visitor.AccessToken);
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Created,
                (await visitorClient.PostAsJsonAsync("/api/messages", new { propertyId, content = $"مرحبا {i}" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await _factory.AuthedClient(owner.AccessToken).PostAsJsonAsync("/api/messages", new { propertyId, content = "أهلاً", receiverId = visitor.Id })).StatusCode);

        var stats = await ReadJson(await _factory.AuthedClient(owner.AccessToken).GetAsync("/api/listing-views/stats?scope=mine"));
        var item = stats.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("listingId").GetGuid() == propertyId);
        Assert.Equal(1, item.GetProperty("contacts").GetInt32());
        Assert.Equal(3, item.GetProperty("messages").GetInt32());
        Assert.Equal(0, item.GetProperty("bookingRequests").GetInt32());
        Assert.Equal(0, item.GetProperty("totalViews").GetInt64());
    }

    // ── an office's short-stay listings ──────────────────────────────────

    [Fact(DisplayName = "Office page: the short-stay search by office returns only that office's published listings")]
    public async Task OfficeFilter_ReturnsOnlyThatOfficesPublishedStays()
    {
        var ownerA = await _factory.SeedUserAsync("officea");
        var ownerB = await _factory.SeedUserAsync("officeb");
        Guid officeA = Guid.Empty, officeB = Guid.Empty;
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var token = Guid.NewGuid().ToString("N")[..8];
            var a = Agency.Create($"A {token}", $"a-{token}", ownerA.Id, "SY", DateTime.UtcNow);
            var b = Agency.Create($"B {token}", $"b-{token}", ownerB.Id, "SY", DateTime.UtcNow);
            db.Agencies.AddRange(a, b);
            await db.SaveChangesAsync();
            (officeA, officeB) = (a.Id, b.Id);
        });

        var (activeA, _) = await SeedAsync(ownerA.Id, agencyId: officeA);
        var (draftA, _) = await SeedAsync(ownerA.Id, agencyId: officeA, publish: false);
        var (activeB, _) = await SeedAsync(ownerB.Id, agencyId: officeB);
        var (independent, _) = await SeedAsync(ownerA.Id);

        var anonymous = _factory.CreateClient();
        var list = await ReadJson(await anonymous.GetAsync($"/api/short-stay/listings?agencyId={officeA}&pageSize=50"));
        var ids = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

        Assert.Contains(activeA, ids);
        Assert.DoesNotContain(draftA, ids);
        Assert.DoesNotContain(activeB, ids);
        Assert.DoesNotContain(independent, ids);

        // Without the filter the page still lists everything published (the filter is the only difference).
        var all = await ReadJson(await anonymous.GetAsync("/api/short-stay/listings?pageSize=50"));
        Assert.True(all.GetProperty("items").GetArrayLength() >= 3);
    }
}
