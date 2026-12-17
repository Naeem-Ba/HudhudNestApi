using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Integration.Tests.Messaging;

namespace HudhudNestApi.Integration.Tests.Bookings;

/// <summary>
/// POST /api/short-stay/listings/{id}/photos over real HTTP and PostgreSQL. Production answered 409
/// "modified at the same time" to a lone host uploading to a fresh listing: the handler added each photo to the
/// tracked listing's collection while the photo already carried a client-generated key, so EF issued an UPDATE of
/// a row that does not exist (0 rows -> DbUpdateConcurrencyException -> 409). Only the Cloudinary call is faked.
/// </summary>
[Trait("Feature", "ShortStay")]
public sealed class ShortStayPhotoUploadHttpTests : IClassFixture<MessagingApiTestFactory>, IAsyncLifetime
{
    // PNG signature + IHDR declaring 1600x1200: the upload path reads the dimensions from the header (watermark work).
    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0x06, 0x40, 0, 0, 0x04, 0xB0, 8, 2, 0, 0, 0,
        1, 2, 3
    ];

    private readonly MessagingApiTestFactory _factory;
    private WebApplicationFactory<Program> _web = null!;
    private FailableMediaStorage _media = null!;

    public ShortStayPhotoUploadHttpTests(MessagingApiTestFactory factory) => _factory = factory;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _media = new FailableMediaStorage();
        _web = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IMediaStorageService>();
            s.AddSingleton<IMediaStorageService>(_media);
        }));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private HttpClient Client(string token)
    {
        var c = _web.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private Task<Guid> SeedListingAsync(Guid ownerId) => _factory.InScopeAsync(async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var type = await db.AccommodationTypes.FirstOrDefaultAsync();
        if (type is null)
        {
            type = AccommodationType.Create($"t-{Guid.NewGuid():N}"[..20], "شقة", "Apartment", "Residential", null, 1);
            db.AccommodationTypes.Add(type);
            await db.SaveChangesAsync();
        }
        var listing = ShortStayListing.Create(ownerId, type.Id, "شقة مفروشة", "وصف كافٍ للإعلان يشرح المكان",
            4, 2, 1, new TimeOnly(14, 0), new TimeOnly(11, 0), 33.5m, 36.3m);
        db.ShortStayListings.Add(listing);
        await db.SaveChangesAsync();
        return listing.Id;
    });

    private static MultipartFormDataContent Form(int count, string type = "image/png", string ext = ".png", byte[]? bytes = null)
    {
        var form = new MultipartFormDataContent();
        for (var i = 0; i < count; i++)
        {
            var part = new ByteArrayContent(bytes ?? Png);
            part.Headers.ContentType = new MediaTypeHeaderValue(type);
            form.Add(part, "files", $"p{i}{ext}");
        }
        return form;
    }

    private Task<List<ShortStayListingPhoto>> PhotosAsync(Guid listingId) => _factory.InScopeAsync(async sp =>
        await sp.GetRequiredService<AppDbContext>().Set<ShortStayListingPhoto>()
            .AsNoTracking().Where(p => p.ShortStayListingId == listingId).OrderBy(p => p.SortOrder).ToListAsync());

    private Task<uint> XminAsync(Guid listingId) => _factory.InScopeAsync(async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var listing = await db.ShortStayListings.SingleAsync(l => l.Id == listingId);
        return (uint)db.Entry(listing).Property("xmin").CurrentValue!;
    });

    [Fact(DisplayName = "Photos: one photo uploads to a fresh listing without a 409")]
    public async Task SinglePhoto_Succeeds()
    {
        var host = await _factory.SeedUserAsync("host");
        var id = await SeedListingAsync(host.Id);
        var response = await Client(host.AccessToken).PostAsync($"/api/short-stay/listings/{id}/photos", Form(1));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var photos = await PhotosAsync(id);
        Assert.Single(photos);
        Assert.True(photos[0].IsMain);
    }

    [Fact(DisplayName = "Photos: several photos in one request are stored once, first one is main, listing row untouched")]
    public async Task SeveralPhotos_OneRequest()
    {
        var host = await _factory.SeedUserAsync("host");
        var id = await SeedListingAsync(host.Id);
        var before = await XminAsync(id);

        var response = await Client(host.AccessToken).PostAsync($"/api/short-stay/listings/{id}/photos", Form(3));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var photos = await PhotosAsync(id);
        Assert.Equal(3, photos.Count);
        Assert.Equal([0, 1, 2], photos.Select(p => p.SortOrder));
        Assert.Single(photos, p => p.IsMain);
        Assert.Equal(photos.Count, photos.Select(p => p.PublicId).Distinct().Count());
        // Adding photos must not rewrite the listing row (no new row version, no concurrency churn).
        Assert.Equal(before, await XminAsync(id));
    }

    [Fact(DisplayName = "Photos: sequential uploads append and keep the existing photos")]
    public async Task SequentialUploads_Append()
    {
        var host = await _factory.SeedUserAsync("host");
        var id = await SeedListingAsync(host.Id);
        var client = Client(host.AccessToken);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/short-stay/listings/{id}/photos", Form(2))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/short-stay/listings/{id}/photos", Form(1))).StatusCode);

        var photos = await PhotosAsync(id);
        Assert.Equal(3, photos.Count);
        Assert.Single(photos, p => p.IsMain);
        Assert.Equal([0, 1, 2], photos.Select(p => p.SortOrder));
    }

    [Fact(DisplayName = "Photos: concurrent uploads of different files never answer a false 409")]
    public async Task ConcurrentUploads_NoFalseConflict()
    {
        var host = await _factory.SeedUserAsync("host");
        var id = await SeedListingAsync(host.Id);
        var client = Client(host.AccessToken);

        var responses = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => client.PostAsync($"/api/short-stay/listings/{id}/photos", Form(1))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var photos = await PhotosAsync(id);
        Assert.Equal(3, photos.Count);
        Assert.Equal(3, photos.Select(p => p.PublicId).Distinct().Count());
        // Parallel requests each see "no photos yet", so more than one may be flagged main; that is a cosmetic
        // ordering matter (a host can reorder), the point here is no false 409 and no lost or duplicated photo.
        Assert.Contains(photos, p => p.IsMain);
    }

    [Fact(DisplayName = "Photos: a real concurrent edit of the listing is still detected as a conflict")]
    public async Task RealConcurrencyConflict_StillDetected()
    {
        var host = await _factory.SeedUserAsync("host");
        var id = await SeedListingAsync(host.Id);

        await _factory.InScopeAsync(async sp =>
        {
            var a = sp.GetRequiredService<AppDbContext>();
            var listing = await a.ShortStayListings.SingleAsync(l => l.Id == id);
            using var other = _factory.Services.CreateScope();
            var b = other.ServiceProvider.GetRequiredService<AppDbContext>();
            var same = await b.ShortStayListings.SingleAsync(l => l.Id == id);
            same.UpdateBasicInfo("عنوان من جلسة أخرى", same.Description, same.Capacity, same.Bedrooms, same.Bathrooms, new TimeOnly(14, 0), new TimeOnly(11, 0), false);
            await b.SaveChangesAsync();

            listing.UpdateBasicInfo("عنوان متعارض", listing.Description, listing.Capacity, listing.Bedrooms, listing.Bathrooms, new TimeOnly(14, 0), new TimeOnly(11, 0), false);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => a.SaveChangesAsync());
        });
    }

    [Fact(DisplayName = "Photos: a retry of a failed upload leaves no duplicates and keeps old photos")]
    public async Task FailedStorage_KeepsExistingAndRetryDoesNotDuplicate()
    {
        var host = await _factory.SeedUserAsync("host");
        var id = await SeedListingAsync(host.Id);
        var client = Client(host.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/short-stay/listings/{id}/photos", Form(1))).StatusCode);

        var uploadedBefore = _media.Uploaded.Count;
        _media.FailNextUploadAfter(1); // second file of the next request fails at the storage provider
        var failed = await client.PostAsync($"/api/short-stay/listings/{id}/photos", Form(2));
        Assert.False(failed.IsSuccessStatusCode);
        Assert.Single(await PhotosAsync(id));
        // The file that did reach the storage before the failure is removed again (no orphan).
        Assert.Equal(_media.Uploaded.Skip(uploadedBefore).OrderBy(x => x), _media.Deleted.OrderBy(x => x));

        _media.FailNextUploadAfter(null);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/short-stay/listings/{id}/photos", Form(2))).StatusCode);
        Assert.Equal(3, (await PhotosAsync(id)).Count);
    }

    [Fact(DisplayName = "Photos: unknown listing 404, someone else's listing 403, bad type 400, anonymous 401")]
    public async Task Guards()
    {
        var host = await _factory.SeedUserAsync("host");
        var stranger = await _factory.SeedUserAsync("stranger");
        var id = await SeedListingAsync(host.Id);

        Assert.Equal(HttpStatusCode.NotFound,
            (await Client(host.AccessToken).PostAsync($"/api/short-stay/listings/{Guid.NewGuid()}/photos", Form(1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client(stranger.AccessToken).PostAsync($"/api/short-stay/listings/{id}/photos", Form(1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Client(host.AccessToken).PostAsync($"/api/short-stay/listings/{id}/photos", Form(1, "application/pdf", ".pdf"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _web.CreateClient().PostAsync($"/api/short-stay/listings/{id}/photos", Form(1))).StatusCode);
        Assert.Empty(await PhotosAsync(id));
    }

    [Fact(DisplayName = "Photos: a file over 5 MB is refused and nothing is stored")]
    public async Task OversizedFile_Refused()
    {
        var host = await _factory.SeedUserAsync("host");
        var id = await SeedListingAsync(host.Id);
        var big = new byte[5_000_100];
        Png.CopyTo(big, 0);
        var response = await Client(host.AccessToken).PostAsync($"/api/short-stay/listings/{id}/photos", Form(1, bytes: big));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await PhotosAsync(id));
    }

    private sealed class FailableMediaStorage : IMediaStorageService
    {
        private int? _failAfter;
        private int _seen;
        public List<string> Uploaded { get; } = new();
        public List<string> Deleted { get; } = new();

        /// <summary>Lets this many uploads succeed, then fails one; null = never fail.</summary>
        public void FailNextUploadAfter(int? successes) { _seen = 0; _failAfter = successes; }

        public Task<MediaUploadResult> UploadImageAsync(Stream content, string fileName, string contentType, string folder, CancellationToken ct = default)
        {
            if (_failAfter is { } n && _seen++ == n)
            {
                _failAfter = null;
                return Task.FromResult(MediaUploadResult.Failed("storage down"));
            }
            var id = $"fake-{Guid.NewGuid():N}";
            lock (Uploaded) Uploaded.Add(id);
            return Task.FromResult(MediaUploadResult.Success($"https://fake.local/{folder}/{id}", id));
        }

        public Task DeleteImageAsync(string publicId, CancellationToken ct = default)
        {
            lock (Deleted) Deleted.Add(publicId);
            return Task.CompletedTask;
        }
    }
}
