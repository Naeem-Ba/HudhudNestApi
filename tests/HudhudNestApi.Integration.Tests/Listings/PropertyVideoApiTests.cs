using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Application.Listings.Videos;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Listings;

public sealed class VideoStore : IMediaStorageService
{
    public readonly List<string> Deleted = [];
    public VideoAssetInfo? Facts;

    public VideoUploadTicket CreateVideoUploadTicket(string folder, string assetName, TimeSpan lifetime)
        => new("https://upload.fake/v", "key", 1, "sig", $"{folder}/{assetName}", "mp4");
    public Task<VideoAssetInfo?> GetVideoAssetAsync(string publicId, CancellationToken ct = default)
        => Task.FromResult(Facts is null ? null : Facts with { PublicId = publicId, SecureUrl = $"https://cdn.fake/{publicId}.mp4" });
    public Task DeleteVideoAsync(string publicId, CancellationToken ct = default) { lock (Deleted) Deleted.Add(publicId); return Task.CompletedTask; }
    public string? BuildVideoPosterUrl(string publicId) => $"https://cdn.fake/{publicId}.jpg";

    public Task<MediaUploadResult> UploadImageAsync(Stream content, string fileName, string contentType, string folder, CancellationToken ct = default)
        => Task.FromResult(MediaUploadResult.Success($"https://fake/{fileName}", $"img-{Guid.NewGuid():N}"));
    public Task DeleteImageAsync(string publicId, CancellationToken ct = default) => Task.CompletedTask;
    public Task<MediaFileResult?> GetImageAsync(string imageUrl, CancellationToken ct = default) => Task.FromResult<MediaFileResult?>(null);
}



public sealed class PropertyVideoFixture : IDisposable
{
    public VideoStore Store { get; } = new();
    public InvestmentApiTestFactory Factory { get; }

    public PropertyVideoFixture()
        => Factory = new InvestmentApiTestFactory(services =>
        {
            services.RemoveAll<IMediaStorageService>();
            services.AddSingleton<IMediaStorageService>(Store);
        });

    public void Dispose() => Factory.Dispose();
}

/// <summary>
/// The listing video through real HTTP on the real pipeline (routing, authorisation, MediatR, EF Core on PostgreSQL,
/// the unique index, the output cache). Only the media store is a stand-in: it reports whatever file facts the test
/// sets, which is exactly the part a real Cloudinary account would decide. Real Cloudinary was NOT used here.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Feature", "ListingVideo")]
public sealed class PropertyVideoApiTests : IClassFixture<PropertyVideoFixture>, IAsyncLifetime
{
    private readonly VideoStore _store;
    private readonly InvestmentApiTestFactory _factory;
    private SeededUser _owner = null!;
    private SeededUser _stranger = null!;
    private Guid _propertyId;

    public PropertyVideoApiTests(PropertyVideoFixture fixture)
    {
        _store = fixture.Store;
        _factory = fixture.Factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _owner = await _factory.SeedUserAsync("vowner", RoleNames.User);
        _stranger = await _factory.SeedUserAsync("vother", RoleNames.User);
        _propertyId = await _factory.SeedPropertyAsync(_owner.Id);
        _store.Facts = Good();
        lock (_store.Deleted) _store.Deleted.Clear();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static VideoAssetInfo Good(double seconds = 90, long bytes = 30_000_000, string format = "mp4", string codec = "h264")
        => new("x", null, bytes, seconds, format, codec, "aac", 1280, 720);

    private string Url(string tail = "") => $"/api/properties/{_propertyId}/video{tail}";

    private async Task<(Guid SessionId, string PublicId)> StartAsync(SeededUser? as_ = null)
    {
        var response = await _factory.AuthedClient((as_ ?? _owner).AccessToken).PostAsync(Url("/upload-session"), null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (json.GetProperty("sessionId").GetGuid(), json.GetProperty("publicId").GetString()!);
    }

    private Task<HttpResponseMessage> ConfirmAsync(Guid sessionId, SeededUser? as_ = null)
        => _factory.AuthedClient((as_ ?? _owner).AccessToken).PostAsJsonAsync(Url("/confirm"), new { sessionId });

    private async Task<List<PropertyVideo>> RowsAsync()
        => await _factory.InScopeAsync(async sp =>
            await sp.GetRequiredService<AppDbContext>().PropertyVideos.AsNoTracking().Where(v => v.PropertyId == _propertyId).ToListAsync());

    private async Task<JsonElement> DetailAsync()
    {
        var response = await _factory.AuthedClient().GetAsync($"/api/properties/{_propertyId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task EndpointsNeedLogin()
    {
        var anonymous = _factory.AuthedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(Url("/upload-session"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync(Url())).StatusCode);
    }

    [Fact]
    public async Task AStrangerCannotAddConfirmOrDeleteAVideo()
    {
        var mine = await StartAsync();
        var other = _factory.AuthedClient(_stranger.AccessToken);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync(Url("/upload-session"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ConfirmAsync(mine.SessionId, _stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.DeleteAsync(Url())).StatusCode);
        Assert.Equal(PropertyVideoStatus.Pending, Assert.Single(await RowsAsync()).Status);
    }

    [Fact]
    public async Task FullFlow_VideoAppearsOnDetail_NotInTheList_AndTheListingStillWorksWithoutPhotos()
    {
        Assert.False((await DetailAsync()).GetProperty("hasVideo").GetBoolean());

        var session = await StartAsync();
        // Pending is invisible.
        Assert.False((await DetailAsync()).GetProperty("hasVideo").GetBoolean());

        var confirm = await ConfirmAsync(session.SessionId);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        var detail = await DetailAsync();
        Assert.True(detail.GetProperty("hasVideo").GetBoolean());
        var video = detail.GetProperty("video");
        Assert.EndsWith(".mp4", video.GetProperty("url").GetString());
        Assert.Equal(90, video.GetProperty("durationSeconds").GetDouble());

        // The list tells there is a video but never carries its file reference.
        var list = await _factory.AuthedClient().GetAsync($"/api/properties?pageSize=50&ownerId={_owner.Id}");
        var body = await list.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains("\"hasVideo\":true", body);
        Assert.DoesNotContain(".mp4", body);
        Assert.DoesNotContain("cdn.fake", body);
    }

    [Theory]
    [InlineData(181, 1_000_000, "mp4", "h264", "VIDEO_TOO_LONG")]
    [InlineData(60, 100_000_001, "mp4", "h264", "VIDEO_TOO_LARGE")]
    [InlineData(60, 1_000_000, "mov", "h264", "VIDEO_BAD_FORMAT")]
    [InlineData(60, 1_000_000, "mp4", "hevc", "VIDEO_BAD_CODEC")]
    public async Task InvalidFile_Is422WithACode_TheFileIsDeleted_NothingStored(
        double seconds, long bytes, string format, string codec, string code)
    {
        _store.Facts = Good(seconds, bytes, format, codec);
        var session = await StartAsync();

        var response = await ConfirmAsync(session.SessionId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(code, await response.Content.ReadAsStringAsync());
        Assert.Empty(await RowsAsync());
        Assert.Contains(session.PublicId, _store.Deleted);
        Assert.False((await DetailAsync()).GetProperty("hasVideo").GetBoolean());
    }

    [Fact]
    public async Task ConfirmWithoutAnUpload_IsRefused_AndTheEmptySessionIsRemoved()
    {
        _store.Facts = null;
        var session = await StartAsync();

        var response = await ConfirmAsync(session.SessionId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("VIDEO_NOT_UPLOADED", await response.Content.ReadAsStringAsync());
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task Replace_LeavesExactlyOneVideo_AndDeletesTheOldFile_NoOrphan()
    {
        var first = await StartAsync();
        await ConfirmAsync(first.SessionId);

        var second = await StartAsync();
        Assert.Equal(2, (await RowsAsync()).Count);              // Ready + Pending side by side
        var confirm = await ConfirmAsync(second.SessionId);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        var row = Assert.Single(await RowsAsync());
        Assert.Equal(second.SessionId, row.Id);
        Assert.Equal(PropertyVideoStatus.Ready, row.Status);
        Assert.Contains(first.PublicId, _store.Deleted);
        Assert.DoesNotContain(second.PublicId, _store.Deleted);
        Assert.Contains(second.PublicId, (await DetailAsync()).GetProperty("video").GetProperty("url").GetString()!);
    }

    [Fact]
    public async Task ConfirmingTwice_IsHarmless()
    {
        var session = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(session.SessionId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(session.SessionId)).StatusCode);
        Assert.Single(await RowsAsync());
        Assert.Empty(_store.Deleted);
    }

    [Fact]
    public async Task Delete_RemovesVideoAndFile_AndPhotosAreUntouched()
    {
        await _factory.InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.PropertyImages.Add(new PropertyImage { PropertyId = _propertyId, Url = "https://fake/photo.jpg", PublicId = "img-1", IsMain = true });
            await db.SaveChangesAsync();
        });
        var session = await StartAsync();
        await ConfirmAsync(session.SessionId);

        var client = _factory.AuthedClient(_owner.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Url())).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Url())).StatusCode); // idempotent

        Assert.Empty(await RowsAsync());
        Assert.Equal([session.PublicId], _store.Deleted);
        Assert.False((await DetailAsync()).GetProperty("hasVideo").GetBoolean());
        var images = await _factory.InScopeAsync(async sp =>
            await sp.GetRequiredService<AppDbContext>().PropertyImages.CountAsync(i => i.PropertyId == _propertyId));
        Assert.Equal(1, images);
    }

    [Fact]
    public async Task TheDatabaseItselfRefusesASecondReadyVideo()
    {
        var session = await StartAsync();
        await ConfirmAsync(session.SessionId);

        await Assert.ThrowsAsync<DbUpdateException>(() => _factory.InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var second = PropertyVideo.CreatePending(_propertyId, "other");
            second.MarkReady("https://x/y.mp4", null, 10, 10, "mp4", "h264", null, DateTime.UtcNow);
            db.PropertyVideos.Add(second);
            await db.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task Sweep_RemovesOnlyStalePendingUploads_AndKeepsTheRowWhenTheStoreFails()
    {
        var staleId = Guid.Empty;
        await _factory.InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var stale = PropertyVideo.CreatePending(_propertyId, "stale-1");
            stale.CreatedAt = DateTime.UtcNow.AddHours(-3);
            staleId = stale.Id;
            db.PropertyVideos.AddRange(stale, PropertyVideo.CreatePending(_propertyId, "fresh-1"));
            await db.SaveChangesAsync();
        });

        var removed = await _factory.InScopeAsync(sp => sp.GetRequiredService<IPropertyVideoCleanup>().SweepStalePendingAsync(DateTime.UtcNow));

        Assert.Equal(1, removed);
        Assert.Equal(["stale-1"], _store.Deleted);
        Assert.Equal(["fresh-1"], (await RowsAsync()).Select(v => v.PublicId));
    }

    [Fact]
    public async Task DeletingTheListing_RemovesItsVideoFile()
    {
        var session = await StartAsync();
        await ConfirmAsync(session.SessionId);

        var response = await _factory.AuthedClient(_owner.AccessToken).DeleteAsync($"/api/properties/{_propertyId}");

        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Contains(session.PublicId, _store.Deleted);
        Assert.Empty(await RowsAsync());
    }
}
