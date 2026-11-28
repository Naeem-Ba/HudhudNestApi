using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.ShortStay.Enums;
using HudhudNestApi.Domain.ShortStay.ValueObjects;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.ShortStay;

namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>
/// The short-stay search on a real PostgreSQL (short-stay search audit S01-S15): one matching word is enough,
/// Arabic spelling variants meet, places are found by id and by name in any language, the dates, guests, minimum
/// stay and instant-booking limits follow the booking's own rules, and the price filter and sort work across
/// currencies. Each test names the audit finding it pins.
/// </summary>
public sealed class ShortStaySearchPostgresTests : LocationTestBase
{
    private static readonly DateOnly Today = HudhudNestApi.Domain.ShortStay.ShortStayBookingPolicy.LocalToday();

    private int _typeId;
    private int _otherTypeId;
    private int _damascusGovId;
    private int _rifGovId;
    private int _mazzehDistrictId;
    private int _villatNeighborhoodId;
    private Guid _pool;
    private Guid _wifi;
    private readonly Dictionary<string, Guid> _ids = new();
    private readonly Dictionary<string, Guid> _unitIds = new();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();

            var type = AccommodationType.Create("flat", "شقة مفروشة", "Furnished apartment", "Residential", null, 1);
            var other = AccommodationType.Create("chalet", "شاليه", "Chalet", "Residential", null, 2);
            db.AccommodationTypes.AddRange(type, other);

            var pool = new Amenity { Name = "Pool" };
            var wifi = new Amenity { Name = "WiFi" };
            db.Amenities.AddRange(pool, wifi);

            // The catalog entries of LocationTestBase map to the older lookup rows a short stay stores.
            var damascus = Governorate.Create("دمشق", "Damascus");
            var rif = Governorate.Create("ريف دمشق", "Rif Dimashq");
            db.Governorates.AddRange(damascus, rif);
            await db.SaveChangesAsync();
            var mazzeh = District.Create(damascus.Id, "المزة", "Mazzeh");
            db.Districts.Add(mazzeh);
            await db.SaveChangesAsync();
            var villat = Neighborhood.Create(mazzeh.Id, "فيلات شرقية", "Villat Sharqiya");
            db.Neighborhoods.Add(villat);

            // Rates as in production: units per US dollar.
            db.Currencies.RemoveRange(await db.Currencies.ToListAsync());
            db.Currencies.AddRange(
                Currency.Create("USD", "US Dollar", "دولار", "$", 1m, isBaseCurrency: true),
                Currency.Create("EUR", "Euro", "يورو", "€", 0.9m),
                Currency.Create("SYP", "Syrian Pound", "ليرة", "ل.س", 100m));
            await db.SaveChangesAsync();

            await db.Locations.Where(l => l.Id == W.DamascusGov).ExecuteUpdateAsync(s => s.SetProperty(l => l.LegacyGovernorateId, damascus.Id));
            await db.Locations.Where(l => l.Id == W.RifGov).ExecuteUpdateAsync(s => s.SetProperty(l => l.LegacyGovernorateId, rif.Id));
            await db.Locations.Where(l => l.Id == W.MazzehDistrict).ExecuteUpdateAsync(s => s.SetProperty(l => l.LegacyDistrictId, mazzeh.Id));
            await db.Locations.Where(l => l.Id == W.VillatNeighborhood).ExecuteUpdateAsync(s => s.SetProperty(l => l.LegacyNeighborhoodId, villat.Id));

            _typeId = type.Id;
            _otherTypeId = other.Id;
            _damascusGovId = damascus.Id;
            _rifGovId = rif.Id;
            _mazzehDistrictId = mazzeh.Id;
            _villatNeighborhoodId = villat.Id;
            _pool = pool.Id;
            _wifi = wifi.Id;
        });
    }

    private sealed record Spec(
        string Title, string Description = "وصف كافٍ للإعلان", string City = "دمشق", int? Governorate = null, int? District = null,
        int? Neighborhood = null, int Capacity = 4, int Bedrooms = 2, decimal Price = 50m, string Currency = "USD",
        int? RoomCapacity = null, bool RoomActive = true, bool UnitActive = true, bool Instant = false, bool Request = true,
        int? TypeId = null, int? MinNights = null, (DateOnly From, DateOnly To)? DatedMinNights = null, int DatedMin = 0,
        bool Publish = true, bool TakenDown = false, Guid[]? Amenities = null, DateTime? PublishedAt = null, int? LocationId = null);

    private async Task<Guid> AddAsync(string key, Spec spec)
    {
        var id = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var listing = ShortStayListing.Create(
                Member.Id, spec.TypeId ?? _typeId, spec.Title, spec.Description, spec.Capacity, spec.Bedrooms, 1,
                new TimeOnly(14, 0), new TimeOnly(11, 0), 33.5m, 36.3m, currencyCode: spec.Currency);
            listing.UpdateLocation(33.5m, 36.3m, spec.Governorate, spec.District, spec.Neighborhood, spec.City, LocationVisibility.Approximate);
            listing.SetLocationId(spec.LocationId);
            listing.UpdateBookingSettings(spec.Instant, spec.Request);

            var roomType = new RoomType
            {
                ShortStayListing = listing,
                Name = "Standard",
                BasePricePerNight = spec.Price,
                Capacity = spec.RoomCapacity,
                IsActive = spec.RoomActive,
            };
            var unit = new AccommodationUnit { RoomType = roomType, Label = "A1", IsActive = spec.UnitActive };
            db.ShortStayListings.Add(listing);
            db.Add(roomType);
            db.Add(unit);
            if (spec.MinNights is { } min)
                db.Add(new MinimumStayRule { RoomType = roomType, MinimumNights = min });
            if (spec.DatedMinNights is { } range)
                db.Add(new MinimumStayRule { RoomType = roomType, MinimumNights = spec.DatedMin, DateRangeStart = range.From, DateRangeEnd = range.To });
            foreach (var amenity in spec.Amenities ?? [])
                db.Set<ShortStayListingAmenity>().Add(new ShortStayListingAmenity { ShortStayListing = listing, AmenityId = amenity });
            await db.SaveChangesAsync();

            if (spec.Publish)
            {
                listing.Publish();
                await db.SaveChangesAsync();
            }

            if (spec.PublishedAt is { } at)
                await db.ShortStayListings.Where(l => l.Id == listing.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.PublishedAt, at));

            if (spec.TakenDown)
            {
                listing.TakeDown(Admin.Id, "مخالفة");
                await db.SaveChangesAsync();
            }

            _unitIds[key] = unit.Id;
            return listing.Id;
        });
        _ids[key] = id;
        return id;
    }

    private Task AddRangeAsync(string key, UnitRangeStatus status, int fromDays, int toDays) => InScope(async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        db.Add(new UnitBookingRange
        {
            UnitId = _unitIds[key],
            CheckIn = Today.AddDays(fromDays),
            CheckOut = Today.AddDays(toDays),
            Status = status,
        });
        await db.SaveChangesAsync();
    });

    private async Task<PagedResult<ShortStayListing>> SearchAsync(ShortStayListingSearchFilter filter)
        => await InScope(async sp => await new ShortStayListingRepository(sp.GetRequiredService<AppDbContext>()).SearchAsync(filter, CancellationToken.None));

    private async Task<string[]> KeysAsync(ShortStayListingSearchFilter filter, bool ordered = false)
    {
        var page = await SearchAsync(filter);
        var keys = page.Items.Select(l => _ids.First(kv => kv.Value == l.Id).Key);
        return (ordered ? keys : keys.OrderBy(k => k, StringComparer.Ordinal)).ToArray();
    }

    private static ShortStayListingSearchFilter F(
        string? term = null, DateOnly? checkIn = null, DateOnly? checkOut = null, int? guests = null, int? locationId = null,
        decimal? min = null, decimal? max = null, string? currency = null, string? sort = null, bool desc = false,
        IReadOnlyList<Guid>? amenities = null, int? bedrooms = null, bool? instant = null, int? typeId = null,
        int? governorate = null, int? district = null, int? neighborhood = null, string? city = null, int page = 1, int pageSize = 100)
        => new()
        {
            SearchTerm = term,
            CheckIn = checkIn,
            CheckOut = checkOut,
            Guests = guests,
            LocationId = locationId,
            MinPrice = min,
            MaxPrice = max,
            CurrencyCode = currency,
            SortBy = sort,
            SortDescending = desc,
            AmenityIds = amenities,
            MinBedrooms = bedrooms,
            InstantBooking = instant,
            AccommodationTypeId = typeId,
            GovernorateId = governorate,
            DistrictId = district,
            NeighborhoodId = neighborhood,
            City = city,
            Page = page,
            PageSize = pageSize,
        };

    // ── keyword search (S01, S02) ─────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S01: one matching word in the title or the description is enough, and a listing with none is excluded")]
    public async Task OneWordIsEnough()
    {
        await AddAsync("title", new Spec("شقة مفروشة وسط المدينة"));
        await AddAsync("desc", new Spec("إقامة هادئة", "المكان مفروشة بالكامل ومريحة"));
        await AddAsync("none", new Spec("بيت ريفي", "حديقة كبيرة وأشجار"));

        Assert.Equal(["desc", "title"], await KeysAsync(F("مفروش")));
        Assert.Equal(["desc", "title"], await KeysAsync(F("شقة مفروشة")));
        Assert.Equal(["none"], await KeysAsync(F("حديقة")));
    }

    [Fact(DisplayName = "S01: the example of the task - three words, any one of them finds the listing")]
    public async Task ThreeWordsExample()
    {
        await AddAsync("a", new Spec("شقة هادئة", "قرب الجامعة", City: "حلب"));
        await AddAsync("b", new Spec("بيت ضيافة", "تدفئة مركزية وإنترنت", City: "دمشق"));
        await AddAsync("c", new Spec("إقامة فاخرة", "مفروشة بالكامل", City: "حمص"));
        await AddAsync("d", new Spec("أرض سكنية", "للبيع", City: "حمص"));

        Assert.Equal(["a", "b", "c"], await KeysAsync(F("شقة دمشق مفروشة")));
    }

    [Fact(DisplayName = "S02: partial words, case, extra spaces and Arabic spelling variants meet in both directions")]
    public async Task SpellingPartialAndCase()
    {
        await AddAsync("teh", new Spec("شقه مفروشه فاخرة"));
        await AddAsync("marbuta", new Spec("شقّة هادئة"));
        await AddAsync("en", new Spec("Modern FLAT with garden"));
        await AddAsync("other", new Spec("Office space"));

        Assert.Equal(["marbuta", "teh"], await KeysAsync(F("شقة")));
        Assert.Equal(["marbuta", "teh"], await KeysAsync(F("شقه")));
        Assert.Equal(["en"], await KeysAsync(F("   gard   ")));
        Assert.Equal(["en"], await KeysAsync(F("modern")));
        Assert.Equal(["teh"], await KeysAsync(F("مفروش")));
    }

    [Fact(DisplayName = "S02: % and _ typed by the user are literal characters, never a match-all")]
    public async Task WildcardsAreLiteral()
    {
        await AddAsync("plain", new Spec("شقة"));
        await AddAsync("pct", new Spec("خصم 50% للإقامات الطويلة"));

        Assert.Equal(["pct"], await KeysAsync(F("50%")));
        Assert.Empty(await KeysAsync(F("%%%")));
        Assert.Empty(await KeysAsync(F("___")));
    }

    [Fact(DisplayName = "S01: no duplicates and the total matches the items, with the page window kept")]
    public async Task NoDuplicatesAndPaging()
    {
        for (var i = 0; i < 7; i++)
            await AddAsync($"l{i}", new Spec($"شقة رقم {i}", "مفروشة", PublishedAt: DateTime.UtcNow.AddMinutes(-i)));

        var first = await SearchAsync(F("شقة مفروشة", page: 1, pageSize: 3));
        var second = await SearchAsync(F("شقة مفروشة", page: 2, pageSize: 3));
        var third = await SearchAsync(F("شقة مفروشة", page: 3, pageSize: 3));

        Assert.Equal(7, first.TotalCount);
        var all = first.Items.Concat(second.Items).Concat(third.Items).Select(l => l.Id).ToList();
        Assert.Equal(7, all.Count);
        Assert.Equal(7, all.Distinct().Count());
    }

    [Fact(DisplayName = "S01: a listing that matches more of the typed words comes first")]
    public async Task MoreWordsRankHigher()
    {
        var older = DateTime.UtcNow.AddDays(-5);
        await AddAsync("one", new Spec("شقة هادئة", "قرب السوق", PublishedAt: DateTime.UtcNow));
        await AddAsync("two", new Spec("شقة مفروشة", "قرب الجامعة", PublishedAt: older));
        await AddAsync("three", new Spec("شقة مفروشة بتدفئة", "قرب الجامعة", PublishedAt: older.AddDays(-1)));

        Assert.Equal(["three", "two", "one"], await KeysAsync(F("شقة مفروشة تدفئة"), ordered: true));
    }

    [Fact(DisplayName = "Regression: an unpublished or taken-down listing is never returned")]
    public async Task HiddenListingsNeverAppear()
    {
        await AddAsync("live", new Spec("شقة معروضة"));
        await AddAsync("draft", new Spec("شقة مسودة", Publish: false));
        await AddAsync("down", new Spec("شقة موقوفة", TakenDown: true));

        Assert.Equal(["live"], await KeysAsync(F("شقة")));
        Assert.Equal(["live"], await KeysAsync(F()));
    }

    // ── places (S06) ──────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S06: a catalog place typed in English finds the listings inside it, whatever their own text says")]
    public async Task PlaceNameInAnyLanguage()
    {
        await AddAsync("rif", new Spec("إقامة هادئة", City: "دوما", Governorate: _rifGovId));
        await AddAsync("dam", new Spec("إقامة قريبة", City: "المالكي", Governorate: _damascusGovId));
        await AddAsync("hom", new Spec("إقامة بعيدة", City: "حمص"));

        Assert.Equal(["rif"], await KeysAsync(F("Rif")));
        Assert.Equal(["dam"], await KeysAsync(F("Damascus")));
        Assert.Equal(["dam", "rif"], await KeysAsync(F("Rif Damascus")));   // one word is enough; Homs has neither
    }

    [Fact(DisplayName = "S06: locationId finds everything inside the place (a district's listings under its governorate, a neighborhood's under its district)")]
    public async Task LocationIdByLevel()
    {
        await AddAsync("gov", new Spec("في المحافظة", Governorate: _damascusGovId));
        await AddAsync("dist", new Spec("في المنطقة", Governorate: _damascusGovId, District: _mazzehDistrictId));
        await AddAsync("nbh", new Spec("في الحي", Governorate: _damascusGovId, District: _mazzehDistrictId, Neighborhood: _villatNeighborhoodId));
        await AddAsync("rif", new Spec("ريف", Governorate: _rifGovId));

        Assert.Equal(["dist", "gov", "nbh"], await KeysAsync(F(locationId: W.DamascusGov)));
        Assert.Equal(["dist", "nbh"], await KeysAsync(F(locationId: W.MazzehDistrict)));
        Assert.Equal(["nbh"], await KeysAsync(F(locationId: W.VillatNeighborhood)));
        Assert.Equal(["rif"], await KeysAsync(F(locationId: W.RifGov)));
        Assert.Empty(await KeysAsync(F(locationId: 999_999)));   // an unknown place matches nothing, not everything
    }

    [Fact(DisplayName = "Short-stay audit G-2: a listing saved against a city (it has a LocationId and no older id at that level) is found by the city and by the governorate above it, and not by another city")]
    public async Task LocationIdFindsListingsLinkedOnlyThroughTheCatalog()
    {
        await AddAsync("dam", new Spec("في مدينة دمشق", Governorate: _damascusGovId, LocationId: W.DamascusCity));
        await AddAsync("douma", new Spec("في دوما", Governorate: _rifGovId, LocationId: W.DoumaCity));
        await AddAsync("legacy", new Spec("قديم بلا معرّف كتالوج", Governorate: _damascusGovId));

        Assert.Equal(["dam"], await KeysAsync(F(locationId: W.DamascusCity)));      // the city level used to match nothing
        Assert.Equal(["douma"], await KeysAsync(F(locationId: W.DoumaCity)));
        Assert.Equal(["dam", "legacy"], await KeysAsync(F(locationId: W.DamascusGov)));   // old ids and catalog ids both count
        Assert.Equal(["douma"], await KeysAsync(F(locationId: W.RifGov)));
    }

    [Fact(DisplayName = "S06: the structured legacy ids filter exactly, and the typed word 'Damascus' does not pull in 'Rural Damascus' when an id is chosen")]
    public async Task LegacyIdsAreExact()
    {
        await AddAsync("dam", new Spec("أ", Governorate: _damascusGovId));
        await AddAsync("dist", new Spec("ب", Governorate: _damascusGovId, District: _mazzehDistrictId));
        await AddAsync("rif", new Spec("ج", Governorate: _rifGovId));

        Assert.Equal(["dam", "dist"], await KeysAsync(F(governorate: _damascusGovId)));
        Assert.Equal(["rif"], await KeysAsync(F(governorate: _rifGovId)));
        Assert.Equal(["dist"], await KeysAsync(F(district: _mazzehDistrictId)));
    }

    // ── dates (S03) ───────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S03: a unit that is reserved, checked in or blocked is excluded; a pending request and the day of departure do not block")]
    public async Task AvailabilityFollowsTheBookingRanges()
    {
        await AddAsync("free", new Spec("حرة"));
        await AddAsync("reserved", new Spec("محجوزة"));
        await AddAsync("blocked", new Spec("محجوبة"));
        await AddAsync("checkedin", new Spec("نازل"));
        await AddAsync("pending", new Spec("طلب معلّق"));
        await AddAsync("adjacent", new Spec("متجاورة"));
        await AddAsync("inactive", new Spec("وحدة معطلة", UnitActive: false));
        await AddRangeAsync("reserved", UnitRangeStatus.Reserved, 6, 9);
        await AddRangeAsync("blocked", UnitRangeStatus.Blocked, 5, 20);
        await AddRangeAsync("checkedin", UnitRangeStatus.CheckedIn, 0, 7);
        await AddRangeAsync("pending", UnitRangeStatus.Pending, 5, 10);
        await AddRangeAsync("adjacent", UnitRangeStatus.Reserved, 2, 5);   // leaves on the day the guest arrives

        Assert.Equal(["adjacent", "free", "pending"], await KeysAsync(F(checkIn: Today.AddDays(5), checkOut: Today.AddDays(8))));
    }

    [Fact(DisplayName = "S03: an inactive room type is not bookable, so its listing is not offered for dates or guests")]
    public async Task InactiveRoomTypeIsExcluded()
    {
        await AddAsync("ok", new Spec("نشطة"));
        await AddAsync("off", new Spec("معطلة", RoomActive: false));

        Assert.Equal(["ok"], await KeysAsync(F(checkIn: Today.AddDays(5), checkOut: Today.AddDays(8))));
        Assert.Equal(["ok"], await KeysAsync(F(guests: 2)));
    }

    [Fact(DisplayName = "S03: the minimum stay of the room is respected, an undated rule always and a dated rule when the arrival is inside it")]
    public async Task MinimumStayIsRespected()
    {
        await AddAsync("none", new Spec("بلا حد"));
        await AddAsync("three", new Spec("ثلاث ليالٍ", MinNights: 3));
        await AddAsync("summer", new Spec("صيفية", DatedMinNights: (Today.AddDays(10), Today.AddDays(20)), DatedMin: 5));

        // one night, arriving outside the summer range
        Assert.Equal(["none", "summer"], await KeysAsync(F(checkIn: Today.AddDays(2), checkOut: Today.AddDays(3))));
        // three nights satisfy the undated rule
        Assert.Equal(["none", "summer", "three"], await KeysAsync(F(checkIn: Today.AddDays(2), checkOut: Today.AddDays(5))));
        // arriving inside the summer range needs five nights
        Assert.Equal(["none"], await KeysAsync(F(checkIn: Today.AddDays(12), checkOut: Today.AddDays(14))));
        Assert.Equal(["none", "summer", "three"], await KeysAsync(F(checkIn: Today.AddDays(12), checkOut: Today.AddDays(17))));
    }

    [Fact(DisplayName = "S03: an instant-booking listing is not offered for a stay the instant booking would refuse (more than 30 days ahead or 30 nights); a request listing is")]
    public async Task InstantBookingLimits()
    {
        await AddAsync("instant", new Spec("فورية", Instant: true, Request: false));
        await AddAsync("request", new Spec("بالطلب"));

        Assert.Equal(["instant", "request"], await KeysAsync(F(checkIn: Today.AddDays(10), checkOut: Today.AddDays(15))));
        Assert.Equal(["request"], await KeysAsync(F(checkIn: Today.AddDays(45), checkOut: Today.AddDays(48))));
        Assert.Equal(["request"], await KeysAsync(F(checkIn: Today.AddDays(2), checkOut: Today.AddDays(40))));
    }

    // ── guests (S04) ──────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S04: guests are compared with the capacity of the room that is booked (room capacity, else the listing's)")]
    public async Task GuestsUseRoomCapacity()
    {
        await AddAsync("inherit", new Spec("ترث السعة", Capacity: 6));
        await AddAsync("small", new Spec("غرفة صغيرة", Capacity: 6, RoomCapacity: 2));
        await AddAsync("big", new Spec("غرفة كبيرة", Capacity: 3, RoomCapacity: 8));

        Assert.Equal(["big", "inherit", "small"], await KeysAsync(F(guests: 2)));
        Assert.Equal(["big", "inherit"], await KeysAsync(F(guests: 5)));
        Assert.Equal(["big"], await KeysAsync(F(guests: 7)));
    }

    [Fact(DisplayName = "S04/S03: guests and dates are tested on the same room")]
    public async Task GuestsAndDatesOnTheSameRoom()
    {
        await AddAsync("a", new Spec("الغرفة الكبيرة محجوزة", Capacity: 2, RoomCapacity: 2));
        await AddAsync("b", new Spec("الغرفة تتسع", Capacity: 2, RoomCapacity: 4));
        await AddRangeAsync("a", UnitRangeStatus.Reserved, 5, 8);

        Assert.Equal(["b"], await KeysAsync(F(guests: 3, checkIn: Today.AddDays(5), checkOut: Today.AddDays(7))));
    }

    // ── price (S05, S13) ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S05: the minimum and the maximum are tested on the SAME room (rooms at 10 and 500 do not match 400 to 450)")]
    public async Task PriceBoundsOnTheSameRoom()
    {
        var hotel = await AddAsync("hotel", new Spec("فندق", Price: 10m));
        await AddAsync("mid", new Spec("وسط", Price: 420m));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var second = new RoomType { ShortStayListingId = hotel, Name = "Suite", BasePricePerNight = 500m };
            db.Add(second);
            db.Add(new AccommodationUnit { RoomType = second, Label = "S1" });
            await db.SaveChangesAsync();
        });

        Assert.Equal(["mid"], await KeysAsync(F(min: 400m, max: 450m, currency: "USD")));
        Assert.Equal(["mid"], await KeysAsync(F(min: 400m, max: 450m)));   // an older client without a currency
        Assert.Equal(["hotel", "mid"], await KeysAsync(F(min: 400m)));
    }

    [Fact(DisplayName = "S05: a price range in a currency converts the listings priced in other currencies (4000 SYP is 40 USD at 100 per dollar)")]
    public async Task PriceRangeConvertsCurrencies()
    {
        await AddAsync("usd", new Spec("دولار", Price: 35m));
        await AddAsync("syp", new Spec("ليرة", Price: 4_000m, Currency: "SYP"));
        await AddAsync("eur", new Spec("يورو", Price: 36m, Currency: "EUR"));   // 40 USD at 0.9
        await AddAsync("rich", new Spec("غالية", Price: 200m));

        // 30..45 USD: 35 USD, 4000 SYP (= 40 USD) and 36 EUR (= 40 USD) are inside; 200 USD is not
        Assert.Equal(["eur", "syp", "usd"], await KeysAsync(F(min: 30m, max: 45m, currency: "USD")));
        // the same ceiling written in lira: 4,500 SYP keeps the lira listing, the 35 USD one (3,500 SYP) and the euro one
        Assert.Equal(["eur", "syp", "usd"], await KeysAsync(F(max: 4_500m, currency: "SYP")));
        Assert.Equal(["rich"], await KeysAsync(F(min: 100m, currency: "USD")));
    }

    [Fact(DisplayName = "S13: sorting by price compares across currencies, ascending and descending, with unpriced listings last")]
    public async Task SortByPriceAcrossCurrencies()
    {
        await AddAsync("usd35", new Spec("أ", Price: 35m));
        await AddAsync("syp4000", new Spec("ب", Price: 4_000m, Currency: "SYP"));   // 40 USD
        await AddAsync("usd20", new Spec("ج", Price: 20m));
        await AddAsync("usd90", new Spec("د", Price: 90m));
        await AddAsync("noroom", new Spec("هـ", RoomActive: false));                  // no active room: no price

        Assert.Equal(["usd20", "usd35", "syp4000", "usd90", "noroom"], await KeysAsync(F(sort: "price"), ordered: true));
        Assert.Equal(["usd90", "syp4000", "usd35", "usd20", "noroom"], await KeysAsync(F(sort: "price", desc: true), ordered: true));
    }

    [Fact(DisplayName = "S13: the default order is the newest first")]
    public async Task DefaultOrderIsNewestFirst()
    {
        await AddAsync("old", new Spec("قديمة", PublishedAt: DateTime.UtcNow.AddDays(-9)));
        await AddAsync("new", new Spec("جديدة", PublishedAt: DateTime.UtcNow));
        await AddAsync("mid", new Spec("وسط", PublishedAt: DateTime.UtcNow.AddDays(-3)));

        Assert.Equal(["new", "mid", "old"], await KeysAsync(F(), ordered: true));
    }

    // ── other filters (S12) ───────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S12: amenities (all of them), bedrooms, instant booking and accommodation type filter in SQL")]
    public async Task OtherFilters()
    {
        await AddAsync("pool", new Spec("مسبح", Bedrooms: 3, Amenities: [_pool], TypeId: _otherTypeId));
        await AddAsync("both", new Spec("الاثنان", Bedrooms: 1, Amenities: [_pool, _wifi], Instant: true));
        await AddAsync("none", new Spec("لا شيء", Bedrooms: 2));

        Assert.Equal(["both", "pool"], await KeysAsync(F(amenities: [_pool])));
        Assert.Equal(["both"], await KeysAsync(F(amenities: [_pool, _wifi])));
        Assert.Equal(["pool"], await KeysAsync(F(bedrooms: 3)));
        Assert.Equal(["both"], await KeysAsync(F(instant: true)));
        Assert.Equal(["pool"], await KeysAsync(F(typeId: _otherTypeId)));
    }

    [Fact(DisplayName = "S01+filters: a keyword combines with the other filters (AND), it never widens them")]
    public async Task KeywordCombinesWithFilters()
    {
        await AddAsync("a", new Spec("شقة مفروشة", Price: 30m, Bedrooms: 2));
        await AddAsync("b", new Spec("شقة مفروشة", Price: 300m, Bedrooms: 2));
        await AddAsync("c", new Spec("شقة مفروشة", Price: 30m, Bedrooms: 1));

        Assert.Equal(["a"], await KeysAsync(F("شقة", max: 100m, currency: "USD", bedrooms: 2)));
    }

    // ── cards: rating (S07) ───────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S07: the rating summaries give each listing's average and count (and nothing for an unreviewed listing)")]
    public async Task RatingSummaries()
    {
        var rated = await AddAsync("rated", new Spec("مقيَّمة"));
        var unrated = await AddAsync("unrated", new Spec("بلا تقييم"));

        var guests = new[] { await Factory.SeedUserAsync("rater1"), await Factory.SeedUserAsync("rater2") };
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var n = 0;
            foreach (var (guest, rating) in new[] { (guests[0], 5), (guests[1], 4) })
            {
                var booking = Booking.Create(
                    _unitIds["rated"], guest.Id, Today.AddDays(10 + n * 5), Today.AddDays(12 + n * 5),
                    GuestComposition.Create(2, 0, 0), BookingMode.Request, PaymentMethod.PayOnArrival, 100m, 0m, 3, true, null, "rules", true);
                db.ShortStayBookings.Add(booking);
                await db.SaveChangesAsync();
                db.ShortStayReviews.Add(ShortStayReview.Create(booking.Id, guest.Id, rated, rating, null));
                n++;
            }
            await db.SaveChangesAsync();
        });

        var summaries = await InScope(async sp => await new ShortStayReviewRepository(sp.GetRequiredService<AppDbContext>())
            .GetRatingSummariesAsync([rated, unrated], CancellationToken.None));

        Assert.Equal(4.5, summaries[rated].Average, 3);
        Assert.Equal(2, summaries[rated].Count);
        Assert.False(summaries.ContainsKey(unrated));

        // and the result card shows it: the endpoint used to answer null and 0 for every listing
        var body = await Json(await Anonymous.GetAsync("/api/short-stay/listings?pageSize=50"), HttpStatusCode.OK);
        var cards = body.GetProperty("items").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetGuid());
        Assert.Equal(4.5, cards[rated].GetProperty("averageRating").GetDouble(), 3);
        Assert.Equal(2, cards[rated].GetProperty("reviewCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, cards[unrated].GetProperty("averageRating").ValueKind);
        Assert.Equal(0, cards[unrated].GetProperty("reviewCount").GetInt32());
    }

    // ── the HTTP endpoint (S15) ───────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S15: the endpoint answers the keyword search and refuses impossible filters with 422")]
    public async Task HttpEndpoint()
    {
        await AddAsync("a", new Spec("شقة مفروشة"));
        await AddAsync("b", new Spec("بيت ريفي"));

        var ok = await Json(await Anonymous.GetAsync("/api/short-stay/listings?searchTerm=%D9%85%D9%81%D8%B1%D9%88%D8%B4%D8%A9"), HttpStatusCode.OK);
        Assert.Equal(1, ok.GetProperty("totalCount").GetInt32());

        foreach (var bad in new[]
                 {
                     "guests=0", "guests=-3", "minBedrooms=-1", "sortBy=zzz", "currencyCode=XXX", "currencyCode=TRY",
                     "minPrice=10&maxPrice=5", $"checkIn={Today.AddDays(900):yyyy-MM-dd}&checkOut={Today.AddDays(903):yyyy-MM-dd}",
                     $"searchTerm={new string('a', 201)}",
                 })
        {
            var response = await Anonymous.GetAsync("/api/short-stay/listings?" + bad);
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{bad} -> {(int)response.StatusCode}");
        }
    }
}
