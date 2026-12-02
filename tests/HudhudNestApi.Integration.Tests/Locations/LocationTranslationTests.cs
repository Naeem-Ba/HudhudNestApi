using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>
/// Place names in the other interface languages: the Turkish name travels from the admin edit to the public catalog and
/// the legacy lookups, and an Arabic spelling can never be stored as the English, German or Turkish name.
/// </summary>
public sealed class LocationTranslationTests : LocationTestBase
{
    [Theory(DisplayName = "Admin create refuses an English, German or Turkish name written in Arabic letters")]
    [InlineData("جديدة عرطوز", null, null)]
    [InlineData("Jdeidet Artouz", "جديدة عرطوز", null)]
    [InlineData("Jdeidet Artouz", null, "جديدة عرطوز")]
    public async Task CreateRefusesArabicInLatinNames(string nameEn, string? nameDe, string? nameTr)
    {
        var body = await Json(await AdminClient.PostAsJsonAsync("/api/admin/locations",
            new { type = "District", parentLocationId = W.DoumaCity, nameAr = "جديدة عرطوز", nameEn, nameDe, nameTr }),
            HttpStatusCode.BadRequest);
        Assert.Contains("Latin", body.ToString());
    }

    [Fact(DisplayName = "Admin update refuses a Turkish name in Arabic letters and keeps the old names")]
    public async Task UpdateRefusesArabicTurkishName()
    {
        await Json(await AdminClient.PutAsJsonAsync($"/api/admin/locations/{W.MazzehDistrict}",
            new { nameTr = "المزة", reason = "test" }), HttpStatusCode.BadRequest);
        var row = await Get(AdminClient, $"/api/admin/locations/{W.MazzehDistrict}");
        Assert.Equal("Mazzeh", row.GetProperty("nameEn").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, row.GetProperty("nameTr").ValueKind);
    }

    [Fact(DisplayName = "A Turkish name set by the admin reaches the public catalog, search and the legacy governorate row")]
    public async Task TurkishNameRoundTrips()
    {
        var updated = await Json(await AdminClient.PutAsJsonAsync($"/api/admin/locations/{W.DamascusGov}",
            new { nameTr = "Şam", reason = "Turkish name" }), HttpStatusCode.OK);
        Assert.Equal("Şam", updated.GetProperty("nameTr").GetString());

        var one = await Get(Anonymous, $"/api/locations/{W.DamascusGov}");
        Assert.Equal("Şam", one.GetProperty("nameTr").GetString());

        // Typed without the Turkish letter, the way most keyboards send it.
        var search = await Get(Anonymous, "/api/locations/search?q=sam&types=Governorate");
        Assert.Contains(W.DamascusGov, Ids(search.GetProperty("items")));

        var legacyTr = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var legacyId = await db.Locations.Where(l => l.Id == W.DamascusGov).Select(l => l.LegacyGovernorateId).SingleAsync();
            Assert.NotNull(legacyId);
            return await db.Governorates.Where(g => g.Id == legacyId).Select(g => g.NameTr).SingleAsync();
        });
        Assert.Equal("Şam", legacyTr);
    }

    [Fact(DisplayName = "A place approved with only its Arabic name gets an empty English name, never a copy of the Arabic")]
    public async Task ArabicOnlyPlaceKeepsEnglishEmpty()
    {
        // The jdeidet Artouz case in production: a user proposal approved without an English name.
        var request = await SubmitAsync(MemberClient, "District", W.DoumaCity, "جديدة عرطوز");
        var approved = await Post(AdminClient, $"/api/admin/locations/requests/{request.GetProperty("id").GetGuid()}/approve", new { notes = "ok" });
        var locationId = approved.GetProperty("locationId").GetInt32();

        var place = await Get(AdminClient, $"/api/admin/locations/{locationId}");
        Assert.Equal(string.Empty, place.GetProperty("nameEn").GetString());
        Assert.Equal("جديدة عرطوز", place.GetProperty("nameAr").GetString());

        var legacyEn = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var legacyId = await db.Locations.Where(l => l.Id == locationId).Select(l => l.LegacyDistrictId).SingleAsync();
            return legacyId is null ? null : await db.Districts.Where(d => d.Id == legacyId).Select(d => d.NameEn).SingleAsync();
        });
        Assert.True(string.IsNullOrEmpty(legacyEn), $"legacy NameEn was '{legacyEn}'");
    }

    [Fact(DisplayName = "Approving a proposal with an English name in Arabic letters is refused")]
    public async Task ApproveRefusesArabicEnglishName()
    {
        var request = await SubmitAsync(MemberClient, "District", W.DoumaCity, "حي التجربة");
        await Post(AdminClient, $"/api/admin/locations/requests/{request.GetProperty("id").GetGuid()}/approve",
            new { notes = "ok", nameEn = "حي التجربة" }, HttpStatusCode.BadRequest);
    }
}
