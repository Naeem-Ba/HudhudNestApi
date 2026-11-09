using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>
/// "Location not found? Suggest adding it" and the Mixed Approval rule, end to end: map search -> signed proof ->
/// proposal -> automatic approval or review, with a scripted map provider and a real database.
/// </summary>
public sealed class LocationRequestFlowTests : LocationTestBase
{
    [Fact(DisplayName = "A street backed by a signed provider result in the right area is approved automatically")]
    public async Task VerifiedStreetIsAutoApproved()
    {
        var place = Street("شارع الأمين", "W1001", DamascusAddress);
        var proof = await ProofForAsync(place, W.VillatNeighborhood, "شارع الأمين");

        var result = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع الأمين", proof);

        Assert.True(result.GetProperty("autoApproved").GetBoolean());
        Assert.Equal("Approved", result.GetProperty("status").GetString());
        Assert.Equal("AUTO_STREET_VERIFIED", result.GetProperty("decisionCode").GetString());
        var id = result.GetProperty("locationId").GetInt32();

        var created = await Get(AdminClient, $"/api/admin/locations/{id}");
        Assert.Equal("Street", created.GetProperty("type").GetString());
        Assert.Equal(W.VillatNeighborhood, created.GetProperty("parentId").GetInt32());
        Assert.Equal("Provider", created.GetProperty("source").GetString());
        Assert.Equal("ODbL-1.0", created.GetProperty("sourceLicense").GetString());
        Assert.True(created.GetProperty("autoApproved").GetBoolean());
        Assert.NotEqual(0m, created.GetProperty("confidenceScore").GetDecimal());

        // Reason for the decision is logged, and the street is now offered to everyone.
        var changes = await Get(AdminClient, $"/api/admin/locations/changes?locationId={id}");
        Assert.Contains(changes.EnumerateArray(), c => c.GetProperty("action").GetString() == "AutoApproved");
        var children = await Get(Anonymous, $"/api/locations/children?parentId={W.VillatNeighborhood}&type=Street");
        Assert.Contains(id, Ids(children));
    }

    [Fact(DisplayName = "The same street typed by hand (no proof) waits for an administrator")]
    public async Task TypedStreetGoesToReview()
    {
        var result = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع الأمين");
        Assert.False(result.GetProperty("autoApproved").GetBoolean());
        Assert.Equal("Pending", result.GetProperty("status").GetString());
        Assert.Equal("UNVERIFIED_SOURCE", result.GetProperty("decisionCode").GetString());
        Assert.Equal(JsonValueKind_Null, result.GetProperty("locationId").ValueKind);
    }

    private const System.Text.Json.JsonValueKind JsonValueKind_Null = System.Text.Json.JsonValueKind.Null;

    [Fact(DisplayName = "A forged or altered proof is ignored: the client cannot invent provider evidence")]
    public async Task ForgedProofIsIgnored()
    {
        var proof = await ProofForAsync(Street("شارع الأمين", "W1002", DamascusAddress), W.VillatNeighborhood, "شارع الأمين");

        var tampered = proof[..^3] + (proof.EndsWith("AAA") ? "BBB" : "AAA");
        var forged = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع الأمين", tampered);
        Assert.Equal("UNVERIFIED_SOURCE", forged.GetProperty("decisionCode").GetString());

        var junk = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع آخر", "{\"provider\":\"fake\"}");
        Assert.Equal("Pending", junk.GetProperty("status").GetString());
    }

    [Fact(DisplayName = "A proof for another kind of place cannot approve a street")]
    public async Task ProofOfAnotherTypeDoesNotApproveAStreet()
    {
        var district = new ProviderPlace("fake", "R77", "District", "المزة", "المزة", 33.5m, 36.27m,
            new[] { new ProviderAddressPart("Governorate", "دمشق") }, "ODbL-1.0");
        var proof = await ProofForAsync(district, W.DamascusCity, "المزة");

        var result = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "المزة", proof);
        Assert.False(result.GetProperty("autoApproved").GetBoolean());
    }

    [Fact(DisplayName = "A street the map puts in another city is not approved even with a valid proof")]
    public async Task StreetConflictingWithChosenAreaGoesToReview()
    {
        // The map says Aleppo; the user chose a neighborhood of Damascus.
        var place = Street("شارع الأمين", "W2001", ("Governorate", "حلب"), ("City", "حلب"), ("District", "الجميلية"));
        // Searched without a scope: inside the neighborhood's scope the map result would not even be offered.
        var proof = await ProofForAsync(place, null, "شارع الأمين");

        var result = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع الأمين", proof);
        Assert.False(result.GetProperty("autoApproved").GetBoolean());
        Assert.Equal("PARENT_CONFLICT", result.GetProperty("decisionCode").GetString());
    }

    [Fact(DisplayName = "A name that differs from the map's name is not approved automatically")]
    public async Task NameMismatchGoesToReview()
    {
        var proof = await ProofForAsync(Street("شارع الأمين", "W2002", DamascusAddress), W.VillatNeighborhood, "شارع الأمين");
        var result = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "طريق المطار القديم", proof);
        Assert.Equal("NAME_MISMATCH", result.GetProperty("decisionCode").GetString());
        Assert.False(result.GetProperty("autoApproved").GetBoolean());
    }

    [Fact(DisplayName = "A district, city or neighborhood is never approved automatically, even with a valid proof")]
    public async Task AdministrativeLevelsAlwaysNeedAPerson()
    {
        var place = new ProviderPlace("fake", "R88", "Neighborhood", "حي الأمراء", "حي الأمراء", 33.5m, 36.27m,
            new[] { new ProviderAddressPart("Governorate", "دمشق"), new ProviderAddressPart("City", "دمشق"), new ProviderAddressPart("District", "المزة") }, "ODbL-1.0");
        var proof = await ProofForAsync(place, W.MazzehDistrict, "حي الأمراء");

        var viaMap = await SubmitAsync(MemberClient, "Neighborhood", W.MazzehDistrict, "حي الأمراء", proof);
        Assert.Equal("Pending", viaMap.GetProperty("status").GetString());
        Assert.Equal("ADMIN_LEVEL_REVIEW", viaMap.GetProperty("decisionCode").GetString());

        var city = await SubmitAsync(MemberClient, "City", W.DamascusGov, "مدينة جديدة");
        Assert.Equal("Pending", city.GetProperty("status").GetString());
        var district = await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي جديد");
        Assert.Equal("Pending", district.GetProperty("status").GetString());

        // None of them exists in the catalog until an administrator decides.
        var children = await Get(Anonymous, $"/api/locations/children?parentId={W.DamascusCity}&type=District");
        Assert.DoesNotContain(children.EnumerateArray(), c => c.GetProperty("nameAr").GetString() == "حي جديد");
    }

    [Fact(DisplayName = "Governorates and countries cannot be proposed from a listing form")]
    public async Task GovernorateProposalIsRefused()
    {
        await Post(MemberClient, "/api/locations/requests",
            new { type = "Governorate", parentLocationId = W.Syria, name = "محافظة جديدة" }, HttpStatusCode.BadRequest);
        await Post(MemberClient, "/api/locations/requests",
            new { type = "Country", parentLocationId = W.Syria, name = "دولة" }, HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName = "An exact duplicate is reported as such and creates nothing")]
    public async Task ExactDuplicateIsDetected()
    {
        var before = (await Get(AdminClient, "/api/admin/locations?pageSize=200")).GetProperty("total").GetInt32();

        // Same district name in Arabic, with and without the article, and by its English name.
        foreach (var name in new[] { "المزة", "مزة", "Mazzeh" })
        {
            var result = await SubmitAsync(MemberClient, "District", W.DamascusCity, name);
            Assert.Equal("Duplicate", result.GetProperty("status").GetString());
            Assert.Equal(W.MazzehDistrict, result.GetProperty("duplicateOfLocationId").GetInt32());
        }

        var after = (await Get(AdminClient, "/api/admin/locations?pageSize=200")).GetProperty("total").GetInt32();
        Assert.Equal(before, after);
    }

    [Fact(DisplayName = "A near-identical street name is held for review instead of creating a twin")]
    public async Task FuzzyDuplicateStreetGoesToReview()
    {
        var first = await ProofForAsync(Street("شارع الأمين العام", "W3001", DamascusAddress), W.VillatNeighborhood, "شارع الأمين العام");
        Assert.True((await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع الأمين العام", first)).GetProperty("autoApproved").GetBoolean());

        // One letter apart: not the same name (so not an exact duplicate), but far too close to approve unseen.
        var second = await ProofForAsync(Street("شارع الأمين العامه", "W3002", DamascusAddress), W.VillatNeighborhood, "شارع الأمين العامه");
        var result = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع الأمين العامه", second);
        Assert.False(result.GetProperty("autoApproved").GetBoolean());
        Assert.Equal("POSSIBLE_DUPLICATE", result.GetProperty("decisionCode").GetString());
    }

    [Fact(DisplayName = "A provider street that is already in the catalog is not offered twice")]
    public async Task KnownProviderStreetIsNotDuplicatedInSuggestions()
    {
        var proof = await ProofForAsync(Street("شارع بغداد", "W3100", DamascusAddress), W.VillatNeighborhood, "شارع بغداد");
        await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع بغداد", proof);

        var again = await Post(MemberClient, "/api/locations/map/search", new { query = "شارع بغداد", parentId = W.VillatNeighborhood, countryCode = "SY", language = "ar" });
        Assert.Equal(1, again.GetProperty("suggestions").EnumerateArray().Count(s => s.GetProperty("name").GetString() == "شارع بغداد"));
    }

    [Fact(DisplayName = "An invalid parent is answered with a refusal and nothing is stored")]
    public async Task InvalidParentIsRefused()
    {
        var result = await SubmitAsync(MemberClient, "Street", 987654321, "شارع الأمين");
        Assert.Equal("Rejected", result.GetProperty("status").GetString());
        Assert.Equal("INVALID_PARENT", result.GetProperty("decisionCode").GetString());

        var bad = await SubmitAsync(MemberClient, "District", W.VillatNeighborhood, "حي تحت حي");
        Assert.Equal("BAD_HIERARCHY", bad.GetProperty("decisionCode").GetString());

        var empty = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "  ");
        Assert.Equal("NAME_INVALID", empty.GetProperty("decisionCode").GetString());
        var digits = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "12345");
        Assert.Equal("NAME_INVALID", digits.GetProperty("decisionCode").GetString());
    }

    [Fact(DisplayName = "The same pending proposal is not queued twice")]
    public async Task PendingProposalIsDeduplicated()
    {
        var a = await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي المهاجرين الجديد");
        var b = await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي المهاجرين الجديد");
        Assert.Equal(a.GetProperty("id").GetGuid(), b.GetProperty("id").GetGuid());
    }

    [Fact(DisplayName = "Administrators can switch automatic street approval off and cap it per user and day")]
    public async Task PolicyControlsAutoApproval()
    {
        var policy = await Get(AdminClient, "/api/admin/locations/policy");
        Assert.True(policy.GetProperty("streetAutoApprovalEnabled").GetBoolean());

        // Daily cap of one: the second verified street of the same user goes to review.
        await Put(new { streetAutoApprovalEnabled = true, streetAutoApprovalMinScore = 0.75m, maxAutoApprovalsPerUserPerDay = 1, fuzzyDuplicateThreshold = 0.85m, externalLookupEnabled = true });
        var p1 = await ProofForAsync(Street("شارع بغداد", "W4001", DamascusAddress), W.VillatNeighborhood, "شارع بغداد");
        Assert.True((await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع بغداد", p1)).GetProperty("autoApproved").GetBoolean());
        var p2 = await ProofForAsync(Street("شارع فارس الخوري", "W4002", DamascusAddress), W.VillatNeighborhood, "شارع فارس الخوري");
        var capped = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع فارس الخوري", p2);
        Assert.Equal("DAILY_AUTO_LIMIT", capped.GetProperty("decisionCode").GetString());

        // Switched off: even a perfect proof is only a proposal.
        await Put(new { streetAutoApprovalEnabled = false, streetAutoApprovalMinScore = 0.75m, maxAutoApprovalsPerUserPerDay = 10, fuzzyDuplicateThreshold = 0.85m, externalLookupEnabled = true });
        var p3 = await ProofForAsync(Street("شارع الثورة", "W4003", DamascusAddress), W.VillatNeighborhood, "شارع الثورة");
        var off = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع الثورة", p3);
        Assert.Equal("AUTO_APPROVAL_OFF", off.GetProperty("decisionCode").GetString());

        // Out-of-range values are rejected; the change history records the policy edits.
        await PutExpect(new { streetAutoApprovalEnabled = true, streetAutoApprovalMinScore = 0.1m, maxAutoApprovalsPerUserPerDay = 10, fuzzyDuplicateThreshold = 0.85m, externalLookupEnabled = true }, HttpStatusCode.BadRequest);
        var log = await Get(AdminClient, "/api/admin/locations/changes?take=50");
        Assert.Contains(log.EnumerateArray(), c => c.GetProperty("action").GetString() == "PolicyUpdated");
    }

    private async Task Put(object body) => await PutExpect(body, HttpStatusCode.OK);

    private async Task PutExpect(object body, HttpStatusCode expected) =>
        await Json(await AdminClient.PutAsJsonAsync("/api/admin/locations/policy", body), expected);

    [Fact(DisplayName = "Map search keeps working when the provider is off, down or rate limited")]
    public async Task ProviderOutageStillReturnsCatalogResults()
    {
        Provider.SearchResults.Add(Street("شارع المزة", "W5001", DamascusAddress));

        var ok = await Post(MemberClient, "/api/locations/map/search", new { query = "المزة", countryCode = "SY", language = "ar" });
        Assert.Equal("ok", ok.GetProperty("providerStatus").GetString());
        Assert.Contains("OpenStreetMap", ok.GetProperty("attribution").GetString());

        foreach (var status in new[] { ProviderStatus.Unavailable, ProviderStatus.RateLimited })
        {
            Provider.Status = status;
            var down = await Post(MemberClient, "/api/locations/map/search", new { query = "المزة", countryCode = "SY", language = "ar" });
            Assert.Equal(status, down.GetProperty("providerStatus").GetString());
            Assert.Contains(down.GetProperty("suggestions").EnumerateArray(), s => s.GetProperty("locationId").ValueKind == System.Text.Json.JsonValueKind.Number);
        }

        Provider.Status = ProviderStatus.Ok;
        Provider.IsEnabled = false;
        var disabled = await Post(MemberClient, "/api/locations/map/search", new { query = "المزة", countryCode = "SY", language = "ar" });
        Assert.Equal("disabled", disabled.GetProperty("providerStatus").GetString());

        // The admin kill switch does the same without a deploy.
        Provider.IsEnabled = true;
        await Put(new { streetAutoApprovalEnabled = true, streetAutoApprovalMinScore = 0.75m, maxAutoApprovalsPerUserPerDay = 10, fuzzyDuplicateThreshold = 0.85m, externalLookupEnabled = false });
        var calls = Provider.SearchCalls;
        var killed = await Post(MemberClient, "/api/locations/map/search", new { query = "المزة", countryCode = "SY", language = "ar" });
        Assert.Equal("disabled", killed.GetProperty("providerStatus").GetString());
        Assert.Equal(calls, Provider.SearchCalls);
    }

    [Fact(DisplayName = "Reverse geocoding suggests the catalog place and a street from the pin")]
    public async Task ReverseSuggestsAddress()
    {
        Provider.ReverseResult = Street("شارع الأمين", "W6001", DamascusAddress);

        var r = await Post(MemberClient, "/api/locations/map/reverse", new { latitude = 33.50m, longitude = 36.27m, language = "ar" });
        Assert.True(r.GetProperty("found").GetBoolean());
        Assert.Equal(W.VillatNeighborhood, r.GetProperty("matched").GetProperty("id").GetInt32());
        var street = r.GetProperty("street");
        Assert.Equal("شارع الأمين", street.GetProperty("name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(street.GetProperty("proof").GetString()));
        Assert.True(JsonKindNull(street.GetProperty("locationId")));

        // The proof from a reverse lookup works exactly like one from a search.
        var submit = await SubmitAsync(MemberClient, "Street", W.VillatNeighborhood, "شارع الأمين", street.GetProperty("proof").GetString());
        Assert.True(submit.GetProperty("autoApproved").GetBoolean());

        // A pin outside anything we know: no match, no crash.
        Provider.ReverseResult = null;
        var none = await Post(MemberClient, "/api/locations/map/reverse", new { latitude = 0m, longitude = 0m, language = "en" });
        Assert.False(none.GetProperty("found").GetBoolean());
    }

    private static bool JsonKindNull(System.Text.Json.JsonElement e) => e.ValueKind == System.Text.Json.JsonValueKind.Null;

    [Fact(DisplayName = "Members see only their own proposals; the admin queue needs the Admin role")]
    public async Task QueueAccess()
    {
        await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي خاص بالعضو");
        var other = await Factory.SeedUserAsync("geoother");
        var otherClient = Factory.AuthedClient(other.AccessToken);

        Assert.Single((await Get(MemberClient, "/api/locations/requests/mine")).EnumerateArray());
        Assert.Empty((await Get(otherClient, "/api/locations/requests/mine")).EnumerateArray());

        await Get(MemberClient, "/api/admin/locations/requests", HttpStatusCode.Forbidden);
        await Get(Anonymous, "/api/admin/locations/requests", HttpStatusCode.Unauthorized);
        var queue = await Get(AdminClient, "/api/admin/locations/requests?status=Pending");
        Assert.Equal(1, queue.GetProperty("total").GetInt32());
    }

    // ── admin decisions ────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Approving a district proposal creates the place, mirrors the legacy row and offers it publicly")]
    public async Task AdminApprovesDistrict()
    {
        var request = await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي القصاع");
        var id = request.GetProperty("id").GetGuid();

        var approved = await Post(AdminClient, $"/api/admin/locations/requests/{id}/approve", new { notes = "ok", nameEn = "Qassa" });
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        var locationId = approved.GetProperty("locationId").GetInt32();

        var place = await Get(AdminClient, $"/api/admin/locations/{locationId}");
        Assert.Equal("District", place.GetProperty("type").GetString());
        Assert.Equal("Qassa", place.GetProperty("nameEn").GetString());
        Assert.False(place.GetProperty("autoApproved").GetBoolean());

        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var row = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == locationId);
            Assert.NotNull(row.LegacyDistrictId); // old screens and saved searches can use it at once
            Assert.True(await db.Districts.AnyAsync(d => d.Id == row.LegacyDistrictId));
        });

        Assert.Contains(locationId, Ids(await Get(Anonymous, $"/api/locations/children?parentId={W.DamascusCity}&type=District")));

        // A decided request cannot be decided again.
        await Post(AdminClient, $"/api/admin/locations/requests/{id}/reject", new { notes = "late" }, HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName = "Reject, needs-correction and duplicate decisions are stored with the administrator's notes")]
    public async Task AdminOtherDecisions()
    {
        var a = (await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي رفض")).GetProperty("id").GetGuid();
        var b = (await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي تصحيح")).GetProperty("id").GetGuid();
        var c = (await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي المزه الغربي")).GetProperty("id").GetGuid();

        Assert.Equal("Rejected", (await Post(AdminClient, $"/api/admin/locations/requests/{a}/reject", new { notes = "غير صحيح" })).GetProperty("status").GetString());
        Assert.Equal("NeedsCorrection", (await Post(AdminClient, $"/api/admin/locations/requests/{b}/needs-correction", new { notes = "أضف الاسم الإنجليزي" })).GetProperty("status").GetString());
        var dup = await Post(AdminClient, $"/api/admin/locations/requests/{c}/duplicate", new { notes = "مكرر", duplicateOfLocationId = W.MazzehDistrict });
        Assert.Equal("Duplicate", dup.GetProperty("status").GetString());
        Assert.Equal(W.MazzehDistrict, dup.GetProperty("duplicateOfLocationId").GetInt32());

        var mine = await Get(MemberClient, "/api/locations/requests/mine");
        var corr = mine.EnumerateArray().First(r => r.GetProperty("id").GetGuid() == b);
        Assert.Equal("أضف الاسم الإنجليزي", corr.GetProperty("reviewNotes").GetString());
        Assert.Equal(Admin.Id, corr.GetProperty("reviewedByUserId").GetGuid());

        // None of the three created a place.
        var districts = await Get(Anonymous, $"/api/locations/children?parentId={W.DamascusCity}&type=District");
        Assert.Equal(2, districts.GetArrayLength());
    }

    [Fact(DisplayName = "A listing that proposed a new neighborhood moves down to it once an administrator approves")]
    public async Task ApprovalRepointsTheListing()
    {
        var propertyId = await Factory.SeedPropertyAsync(Member.Id);
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var p = await db.Properties.SingleAsync(x => x.Id == propertyId);
            p.LocationId = W.MazzehDistrict;
            await db.SaveChangesAsync();
        });

        var request = await SubmitAsync(MemberClient, "Neighborhood", W.MazzehDistrict, "حي الجلاء", propertyId: propertyId);
        var approved = await Post(AdminClient, $"/api/admin/locations/requests/{request.GetProperty("id").GetGuid()}/approve", new { });
        var locationId = approved.GetProperty("locationId").GetInt32();

        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.Equal(locationId, (await db.Properties.AsNoTracking().SingleAsync(x => x.Id == propertyId)).LocationId);
        });
    }
}
