using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>
/// Stand-in for the external map provider. The real one (Nominatim) cannot be reached from the test machine and a
/// test must never depend on a third party, so the answers are scripted; everything else (catalog, proof signing,
/// approval policy, EF Core / PostgreSQL) is the real code.
/// </summary>
public sealed class FakeGeocodingProvider : IGeocodingProvider
{
    public string Name => "fake";
    public bool IsEnabled { get; set; } = true;
    public string Status { get; set; } = ProviderStatus.Ok;
    public List<ProviderPlace> SearchResults { get; } = new();
    public ProviderPlace? ReverseResult { get; set; }
    public int SearchCalls { get; private set; }
    public int ReverseCalls { get; private set; }

    public Task<ProviderResult<IReadOnlyList<ProviderPlace>>> SearchAsync(string query, string countryCode, string language, CancellationToken ct = default)
    {
        SearchCalls++;
        IReadOnlyList<ProviderPlace> value = Status == ProviderStatus.Ok ? SearchResults.ToList() : Array.Empty<ProviderPlace>();
        return Task.FromResult(new ProviderResult<IReadOnlyList<ProviderPlace>>(value, Status));
    }

    public Task<ProviderResult<ProviderPlace?>> ReverseAsync(decimal latitude, decimal longitude, string language, CancellationToken ct = default)
    {
        ReverseCalls++;
        return Task.FromResult(new ProviderResult<ProviderPlace?>(Status == ProviderStatus.Ok ? ReverseResult : null, Status));
    }
}

/// <summary>The ids of the small catalog every location test starts from (built through the real admin service).</summary>
public sealed record LocationWorld(
    int Syria,
    int DamascusGov,
    int RifGov,
    int AleppoGov,
    int DamascusCity,
    int DoumaCity,
    int AleppoCity,
    int MazzehDistrict,
    int JamiliyahDamascus,
    int JamiliyahAleppo,
    int VillatNeighborhood);

public abstract class LocationTestBase : IAsyncLifetime
{
    protected const string AdminRole = "Admin";

    protected readonly FakeGeocodingProvider Provider = new();
    protected InvestmentApiTestFactory Factory { get; }
    protected SeededUser Admin { get; private set; } = null!;
    protected SeededUser Member { get; private set; } = null!;
    protected HttpClient AdminClient { get; private set; } = null!;
    protected HttpClient MemberClient { get; private set; } = null!;
    protected HttpClient Anonymous { get; private set; } = null!;
    protected LocationWorld W { get; private set; } = null!;

    protected LocationTestBase()
    {
        Factory = new InvestmentApiTestFactory(services =>
        {
            services.RemoveAll<IGeocodingProvider>();
            services.AddSingleton<IGeocodingProvider>(Provider);
        });
    }

    public virtual async Task InitializeAsync()
    {
        await Factory.PrepareDatabaseAsync();
        Admin = await Factory.SeedUserAsync("geoadmin", AdminRole);
        Member = await Factory.SeedUserAsync("geomember");
        AdminClient = Factory.AuthedClient(Admin.AccessToken);
        MemberClient = Factory.AuthedClient(Member.AccessToken);
        Anonymous = Factory.AuthedClient();
        W = await SeedCatalogAsync();
    }

    public Task DisposeAsync()
    {
        Factory.Dispose();
        return Task.CompletedTask;
    }

    private Task<LocationWorld> SeedCatalogAsync() => Factory.InScopeAsync(async sp =>
    {
        var admin = sp.GetRequiredService<ILocationAdminService>();
        var db = sp.GetRequiredService<AppDbContext>();

        // The test factory empties every table, including the one-row policy table; production always has it.
        db.LocationPolicySettings.Add(new LocationPolicySettings());
        await db.SaveChangesAsync();

        async Task<int> Add(string type, int? parent, string ar, string en, string? country = null) =>
            (await admin.CreateAsync(Admin.Id, new CreateLocationDto(type, parent, country, ar, en, null, null, null, null, null))).Id;

        var sy = await Add("Country", null, "سوريا", "Syria", "SY");
        var damascus = await Add("Governorate", sy, "دمشق", "Damascus");
        var rif = await Add("Governorate", sy, "ريف دمشق", "Rif Dimashq");
        var aleppo = await Add("Governorate", sy, "حلب", "Aleppo");
        var damascusCity = await Add("City", damascus, "دمشق", "Damascus City");
        var douma = await Add("City", rif, "دوما", "Douma");
        var aleppoCity = await Add("City", aleppo, "حلب", "Aleppo City");
        var mazzeh = await Add("District", damascusCity, "المزة", "Mazzeh");
        var jamD = await Add("District", damascusCity, "الجميلية", "Jamiliyah");
        var jamA = await Add("District", aleppoCity, "الجميلية", "Jamiliyah");
        var villat = await Add("Neighborhood", mazzeh, "فيلات شرقية", "Villat Sharqiya");

        return new LocationWorld(sy, damascus, rif, aleppo, damascusCity, douma, aleppoCity, mazzeh, jamD, jamA, villat);
    });

    // ── helpers ────────────────────────────────────────────────────────────────────────────────

    protected static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    protected static IEnumerable<int> Ids(JsonElement array) => array.EnumerateArray().Select(e => e.GetProperty("id").GetInt32());

    protected Task<JsonElement> Get(HttpClient client, string url, HttpStatusCode expected = HttpStatusCode.OK) =>
        client.GetAsync(url).ContinueWith(t => Json(t.Result, expected)).Unwrap();

    protected Task<JsonElement> Post(HttpClient client, string url, object? body, HttpStatusCode expected = HttpStatusCode.OK) =>
        client.PostAsJsonAsync(url, body ?? new { }).ContinueWith(t => Json(t.Result, expected)).Unwrap();

    protected Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action) => Factory.InScopeAsync(action);

    protected Task InScope(Func<IServiceProvider, Task> action) => Factory.InScopeAsync(action);

    /// <summary>A provider street result with the address levels of the Mazzeh / Villat Sharqiya fixture.</summary>
    protected static ProviderPlace Street(string name, string placeId, params (string Type, string Name)[] address) =>
        new("fake", placeId, "Street", name, $"{name}, دمشق, سوريا", 33.5000m, 36.2700m,
            address.Select(a => new ProviderAddressPart(a.Type, a.Name)).ToList(), "ODbL-1.0");

    protected static readonly (string, string)[] DamascusAddress =
    {
        ("Governorate", "دمشق"), ("City", "دمشق"), ("District", "المزة"), ("Neighborhood", "فيلات شرقية")
    };

    /// <summary>Runs the real map search so the proof in the answer is a genuine server signature.</summary>
    protected async Task<string> ProofForAsync(ProviderPlace place, int? parentId, string query)
    {
        Provider.SearchResults.Clear();
        Provider.SearchResults.Add(place);
        var result = await Post(MemberClient, "/api/locations/map/search", new { query, parentId, countryCode = "SY", language = "ar" });
        var hit = result.GetProperty("suggestions").EnumerateArray()
            .First(s => s.GetProperty("source").GetString() == "provider" && s.GetProperty("externalPlaceId").GetString() == place.PlaceId);
        return hit.GetProperty("proof").GetString()!;
    }

    protected Task<JsonElement> SubmitAsync(HttpClient client, string type, int parentId, string name, string? proof = null, decimal? lat = null, decimal? lng = null, Guid? propertyId = null) =>
        Post(client, "/api/locations/requests", new { type, parentLocationId = parentId, name, proof, latitude = lat, longitude = lng, propertyId });
}
