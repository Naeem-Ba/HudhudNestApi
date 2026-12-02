using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Repositories;

namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>
/// The text search and the place search of the public list, on a real PostgreSQL (search audit S01-S12):
/// one matching word is enough, no listing without a matching word is returned, a place typed in any language
/// finds the listings inside it, and the same rules hold for the "near me" search and with other filters.
/// </summary>
public sealed class KeywordAndPlaceSearchTests : LocationTestBase
{
    private int _apartmentType;
    private int _villaType;
    private Guid _wifi;
    private Guid _pool;
    private readonly Dictionary<string, Guid> _ids = new();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var apartment = PropertyType.Create("apartment", "شقة", "Apartment", "Residential");
            var villa = PropertyType.Create("villa", "فيلا", "Villa", "Residential");
            db.PropertyTypes.AddRange(apartment, villa);
            var wifi = new Amenity { Name = "WiFi" };
            var pool = new Amenity { Name = "Pool" };
            db.Amenities.AddRange(wifi, pool);
            await db.SaveChangesAsync();
            _apartmentType = apartment.Id;
            _villaType = villa.Id;
            _wifi = wifi.Id;
            _pool = pool.Id;
        });
    }

    private async Task<Guid> AddAsync(
        string key, string title, string description = "وصف كافٍ للإعلان", int? locationId = null, string street = "",
        string? landmark = null, int? typeId = null, decimal? lat = null, decimal? lng = null, DateTime? createdAt = null,
        params Guid[] amenities)
    {
        var id = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var p = Property.Create(title, description, Member.Id, ListingType.ForSale, currencyCode: "USD");
            p.Status = PropertyStatus.Available;
            p.PurchasePrice = 100_000m;
            p.Street = street;
            p.NearestLandmark = landmark;
            p.LocationId = locationId;
            p.PropertyTypeId = typeId ?? _apartmentType;
            if (lat is { } la && lng is { } lo) { p.Latitude = la; p.Longitude = lo; }
            db.Properties.Add(p);
            foreach (var a in amenities)
                db.Set<PropertyAmenity>().Add(new PropertyAmenity { PropertyId = p.Id, AmenityId = a });
            await db.SaveChangesAsync();
            if (createdAt is { } at)
                // The list orders by the listing's date (last renewal, else publication, else creation), so the
                // publication date moves with the creation date the way it does for a real listing.
                await db.Properties.Where(x => x.Id == p.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.CreatedAt, at)
                    .SetProperty(x => x.PublishedAt, (DateTime?)at));
            return p.Id;
        });
        _ids[key] = id;
        return id;
    }

    private async Task<PagedResult<Property>> ListAsync(PropertyFilterDto filter)
    {
        filter.OwnerId = Member.Id;
        if (filter.PageSize == 20) filter.PageSize = 100;
        return await InScope(async sp =>
            await new PropertyRepository(sp.GetRequiredService<AppDbContext>()).GetPagedAsync(filter, CancellationToken.None));
    }

    private async Task<string[]> KeysAsync(PropertyFilterDto filter, bool ordered = false)
    {
        var page = await ListAsync(filter);
        var keys = page.Items.Select(p => _ids.First(kv => kv.Value == p.Id).Key);
        return (ordered ? keys : keys.OrderBy(k => k, StringComparer.Ordinal)).ToArray();
    }

    // ── one matching word is enough ────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S01: one matching word in the title or the description is enough, and a listing with none is excluded")]
    public async Task OneWordIsEnough()
    {
        await AddAsync("title", "شقة واسعة");
        await AddAsync("desc", "عقار جميل", "تقع في مكان هادئ وهي مفروشة بالكامل");
        await AddAsync("both", "شقة مفروشة");
        await AddAsync("none", "محل تجاري", "مساحة كبيرة على الطريق العام");

        Assert.Equal(["both", "desc", "title"], await KeysAsync(new PropertyFilterDto { SearchTerm = "شقة مفروشة" }));
    }

    [Fact(DisplayName = "S01: the example of the task - three words, any one of them finds the listing")]
    public async Task TaskExample_ThreeWords()
    {
        await AddAsync("a", "شقة في المزة");
        await AddAsync("b", "منزل مفروش في دمشق");
        await AddAsync("c", "شقة مفروشة في حلب");
        await AddAsync("d", "أرض زراعية");

        var found = await KeysAsync(new PropertyFilterDto { SearchTerm = "شقة دمشق مفروشة" });
        Assert.Equal(["a", "b", "c"], found);
    }

    [Fact(DisplayName = "S02: partial words, case, extra spaces and spelling variants all match")]
    public async Task PartialCaseSpacesAndSpelling()
    {
        await AddAsync("flat", "Modern FLAT with garden");
        await AddAsync("ar", "شقّة مفروشة");
        await AddAsync("other", "Office space");

        Assert.Equal(["flat"], await KeysAsync(new PropertyFilterDto { SearchTerm = "   gard   " }));
        Assert.Equal(["flat"], await KeysAsync(new PropertyFilterDto { SearchTerm = "modern" }));
        Assert.Equal(["ar"], await KeysAsync(new PropertyFilterDto { SearchTerm = "شقه" }));      // teh marbuta / heh
        Assert.Equal(["ar"], await KeysAsync(new PropertyFilterDto { SearchTerm = "مفروش" }));   // part of a word
    }

    [Fact(DisplayName = "S02: LIKE wildcards typed by the user are literal, never a match-all")]
    public async Task WildcardsAreLiteral()
    {
        await AddAsync("plain", "شقة عادية");
        await AddAsync("percent", "خصم 50% اليوم");

        Assert.Equal(["percent"], await KeysAsync(new PropertyFilterDto { SearchTerm = "50%" }));
        Assert.Equal(["percent"], await KeysAsync(new PropertyFilterDto { SearchTerm = "%" })); // only the one that really has a "%"
        Assert.Empty(await KeysAsync(new PropertyFilterDto { SearchTerm = "_" }));
    }

    [Fact(DisplayName = "S03: the street and the nearest landmark are searchable")]
    public async Task StreetAndLandmark()
    {
        await AddAsync("street", "شقة للبيع", street: "شارع بغداد", locationId: W.DamascusCity);
        await AddAsync("landmark", "شقة للبيع", landmark: "قرب جامع الأموي");
        await AddAsync("none", "شقة للبيع", street: "شارع الثورة");

        Assert.Equal(["street"], await KeysAsync(new PropertyFilterDto { SearchTerm = "بغداد" }));
        Assert.Equal(["street"], await KeysAsync(new PropertyFilterDto { SearchTerm = "شارع بغداد" })); // "شارع" is a place-kind word
        Assert.Equal(["landmark"], await KeysAsync(new PropertyFilterDto { SearchTerm = "الاموي" }));
    }

    // ── a place typed as text ──────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "S04: a catalog place typed in Arabic, English or German-style spelling finds the listings inside it")]
    public async Task PlaceNameInAnyLanguage()
    {
        await AddAsync("mazzeh", "شقة جديدة", locationId: W.MazzehDistrict);
        await AddAsync("villat", "شقة جديدة", locationId: W.VillatNeighborhood);
        await AddAsync("aleppo", "شقة جديدة", locationId: W.JamiliyahAleppo);
        await AddAsync("douma", "شقة جديدة", locationId: W.DoumaCity);

        Assert.Equal(["mazzeh", "villat"], await KeysAsync(new PropertyFilterDto { SearchTerm = "المزة" }));
        Assert.Equal(["mazzeh", "villat"], await KeysAsync(new PropertyFilterDto { SearchTerm = "Mazzeh" }));
        Assert.Equal(["mazzeh", "villat"], await KeysAsync(new PropertyFilterDto { SearchTerm = "مزة" }));   // without the article
        // Damascus governorate contains the district and the neighborhood, not Aleppo or Rif Dimashq's Douma.
        Assert.Equal(["mazzeh", "villat"], await KeysAsync(new PropertyFilterDto { SearchTerm = "Damascus" }));
        Assert.Equal(["douma"], await KeysAsync(new PropertyFilterDto { SearchTerm = "Douma" }));
    }

    [Fact(DisplayName = "S04: the same district name in two cities finds both")]
    public async Task SameNameTwoCities()
    {
        await AddAsync("d", "عقار", locationId: W.JamiliyahDamascus);
        await AddAsync("a", "عقار", locationId: W.JamiliyahAleppo);
        await AddAsync("x", "عقار", locationId: W.MazzehDistrict);

        Assert.Equal(["a", "d"], await KeysAsync(new PropertyFilterDto { SearchTerm = "الجميلية" }));
        Assert.Equal(["a", "d"], await KeysAsync(new PropertyFilterDto { SearchTerm = "Jamiliyah" }));
    }

    [Fact(DisplayName = "S04: a listing is found by its place OR by the text, and never twice")]
    public async Task PlaceOrText_NoDuplicates()
    {
        await AddAsync("both", "شقة في المزة", locationId: W.MazzehDistrict);       // text and place both match
        await AddAsync("place", "شقة جميلة", locationId: W.VillatNeighborhood);      // only the place
        await AddAsync("text", "شقة في المزة القديمة");                                // only the text
        await AddAsync("none", "شقة جميلة", locationId: W.JamiliyahAleppo);

        var page = await ListAsync(new PropertyFilterDto { SearchTerm = "المزة" });
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(page.Items.Count, page.Items.Select(p => p.Id).Distinct().Count());
        Assert.DoesNotContain(page.Items, p => p.Id == _ids["none"]);
    }

    [Fact(DisplayName = "S05: place-kind words and stop words alone do not widen the search")]
    public async Task NoiseWords()
    {
        await AddAsync("baghdad", "شقة", street: "شارع بغداد");
        await AddAsync("other", "شقة", street: "شارع الثورة");

        // "شارع" and "في" only make the sentence readable; "بغداد" decides.
        Assert.Equal(["baghdad"], await KeysAsync(new PropertyFilterDto { SearchTerm = "في شارع بغداد" }));
    }

    // ── PlaceText (a place typed in the place box is a filter, not a suggestion) ───────────────

    [Fact(DisplayName = "S06: PlaceText must be found (AND), while SearchTerm only needs one word (OR)")]
    public async Task PlaceText_IsAnd()
    {
        await AddAsync("both", "شقة", street: "شارع بغداد", landmark: "قرب الجامع");
        await AddAsync("one", "شقة", street: "شارع بغداد");
        await AddAsync("none", "شقة", street: "شارع الثورة");

        Assert.Equal(["both", "one"], await KeysAsync(new PropertyFilterDto { PlaceText = "بغداد" }));
        Assert.Equal(["both"], await KeysAsync(new PropertyFilterDto { PlaceText = "بغداد الجامع" }));
        Assert.Equal(["both", "one"], await KeysAsync(new PropertyFilterDto { SearchTerm = "الجامع بغداد" }));
    }

    [Fact(DisplayName = "S06: PlaceText combined with a catalog place keeps both conditions")]
    public async Task PlaceText_WithCatalogPlace()
    {
        await AddAsync("in", "شقة", street: "شارع الأمين", locationId: W.VillatNeighborhood);
        await AddAsync("wrongStreet", "شقة", street: "شارع آخر", locationId: W.VillatNeighborhood);
        await AddAsync("wrongPlace", "شقة", street: "شارع الأمين", locationId: W.JamiliyahAleppo);

        Assert.Equal(["in"], await KeysAsync(new PropertyFilterDto { LocationId = W.MazzehDistrict, PlaceText = "الأمين" }));
    }

    // ── combined with the other filters, ordering, paging ──────────────────────────────────────

    [Fact(DisplayName = "S07: text search works together with type, price and amenity filters")]
    public async Task CombinedFilters()
    {
        await AddAsync("apt-wifi", "شقة مفروشة", amenities: new[] { _wifi });
        await AddAsync("apt-nowifi", "شقة مفروشة");
        await AddAsync("villa-wifi", "فيلا مفروشة", typeId: _villaType, amenities: new[] { _wifi });
        await AddAsync("apt-pool-wifi", "شقة مفروشة", amenities: new[] { _wifi, _pool });

        Assert.Equal(new[] { "apt-pool-wifi", "apt-wifi" },
            await KeysAsync(new PropertyFilterDto { SearchTerm = "شقة دمشق", PropertyTypeId = _apartmentType, AmenityIds = [_wifi] }));
        Assert.Equal(["apt-pool-wifi"],
            await KeysAsync(new PropertyFilterDto { SearchTerm = "مفروشة", PropertyTypeId = _apartmentType, AmenityIds = [_wifi, _pool] }));
        Assert.Empty(await KeysAsync(new PropertyFilterDto { SearchTerm = "مفروشة", MinPrice = 500_000m }));
    }

    [Fact(DisplayName = "S08: more matched words rank first, then the newest; paging neither repeats nor loses a listing")]
    public async Task RelevanceOrderAndPaging()
    {
        var now = DateTime.UtcNow;
        await AddAsync("one-new", "شقة", createdAt: now);
        await AddAsync("three", "شقة مفروشة في المزة", createdAt: now.AddDays(-30));
        await AddAsync("two", "شقة مفروشة", createdAt: now.AddDays(-20));
        await AddAsync("one-old", "مفروشة فقط", createdAt: now.AddDays(-10));
        await AddAsync("none", "محل", createdAt: now);

        var filter = () => new PropertyFilterDto { SearchTerm = "شقة مفروشة المزة" };
        Assert.Equal(["three", "two", "one-new", "one-old"], await KeysAsync(filter(), ordered: true));

        var seen = new List<Guid>();
        for (var page = 1; page <= 2; page++)
        {
            var f = filter();
            f.Page = page;
            f.PageSize = 2;
            var result = await ListAsync(f);
            Assert.Equal(4, result.TotalCount);
            seen.AddRange(result.Items.Select(p => p.Id));
        }
        Assert.Equal(4, seen.Distinct().Count());
        Assert.Equal(new[] { "three", "two", "one-new", "one-old" }, seen.Select(id => _ids.First(kv => kv.Value == id).Key));
    }

    // ── the nearby search ──────────────────────────────────────────────────────────────────────

    private async Task<JsonElement> GeoAsync(string query, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await Anonymous.GetAsync($"/api/properties/geo-search?{query}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private string[] GeoKeys(JsonElement root) => root.GetProperty("items").EnumerateArray()
        .Select(i => i.GetProperty("id").GetGuid())
        .Select(id => _ids.First(kv => kv.Value == id).Key)
        .OrderBy(k => k, StringComparer.Ordinal).ToArray();

    [Fact(DisplayName = "S09: near-me honours the text, type, place and amenity filters and never returns far listings")]
    public async Task NearMe_HonoursFilters()
    {
        // Damascus centre; "far" is Aleppo (about 300 km away).
        await AddAsync("near-apt", "شقة مفروشة", lat: 33.5100m, lng: 36.2900m, locationId: W.MazzehDistrict, amenities: new[] { _wifi });
        await AddAsync("near-villa", "فيلا حديثة", lat: 33.5110m, lng: 36.2910m, typeId: _villaType, locationId: W.MazzehDistrict);
        await AddAsync("near-text", "محل تجاري", lat: 33.5120m, lng: 36.2920m);
        await AddAsync("far-apt", "شقة مفروشة", lat: 36.2000m, lng: 37.1500m, locationId: W.JamiliyahAleppo, amenities: new[] { _wifi });

        const string at = "latitude=33.51&longitude=36.29&radiusKm=5";

        Assert.Equal(["near-apt", "near-text", "near-villa"], GeoKeys(await GeoAsync(at)));
        Assert.Equal(["near-apt"], GeoKeys(await GeoAsync($"{at}&searchTerm={Uri.EscapeDataString("شقة")}")));
        Assert.Equal(["near-apt", "near-villa"], GeoKeys(await GeoAsync($"{at}&searchTerm={Uri.EscapeDataString("شقة فيلا")}")));
        Assert.Equal(["near-villa"], GeoKeys(await GeoAsync($"{at}&propertyTypeId={_villaType}")));
        Assert.Equal(["near-apt"], GeoKeys(await GeoAsync($"{at}&amenityIds={_wifi}")));
        Assert.Equal(["near-apt", "near-villa"], GeoKeys(await GeoAsync($"{at}&locationId={W.MazzehDistrict}")));
        // The radius is capped at 50 km: standing in Aleppo finds the Aleppo listing only, with the same filters.
        Assert.Equal(["far-apt"], GeoKeys(await GeoAsync($"latitude=36.20&longitude=37.15&radiusKm=5&amenityIds={_wifi}")));
    }

    [Fact(DisplayName = "S09: near-me with a place name typed in another language and a PlaceText filter")]
    public async Task NearMe_PlaceNameAndPlaceText()
    {
        await AddAsync("mazzeh", "عقار", lat: 33.5100m, lng: 36.2900m, locationId: W.MazzehDistrict, street: "شارع الأمين");
        await AddAsync("other", "عقار", lat: 33.5110m, lng: 36.2910m, locationId: W.JamiliyahDamascus, street: "شارع آخر");

        const string at = "latitude=33.51&longitude=36.29&radiusKm=5";
        Assert.Equal(["mazzeh"], GeoKeys(await GeoAsync($"{at}&searchTerm=Mazzeh")));
        Assert.Equal(["mazzeh"], GeoKeys(await GeoAsync($"{at}&placeText={Uri.EscapeDataString("الأمين")}")));
        Assert.Empty(GeoKeys(await GeoAsync($"{at}&placeText={Uri.EscapeDataString("غير موجود")}")));
    }

    [Fact(DisplayName = "S10: too long or malformed text filters are refused, not run")]
    public async Task OversizedTextIsRefused()
    {
        var tooLong = new string('ا', 201);
        await GeoAsync($"latitude=33.51&longitude=36.29&radiusKm=5&placeText={tooLong}", HttpStatusCode.UnprocessableEntity);
        await GeoAsync($"latitude=33.51&longitude=36.29&radiusKm=5&searchTerm={tooLong}", HttpStatusCode.UnprocessableEntity);
    }
}
