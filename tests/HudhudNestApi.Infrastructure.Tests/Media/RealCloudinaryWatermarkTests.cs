using System.Net;
using System.Text;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Images;
using HudhudNestApi.Infrastructure.Media;

namespace HudhudNestApi.Infrastructure.Tests.Media;

/// <summary>
/// Real-provider tests of watermark design A' (ID RC-xx). They run ONLY when a separate TEST Cloudinary cloud is configured:
/// CLOUDINARY_SPIKE_CLOUD_NAME / _API_KEY / _API_SECRET plus SPIKE_CONFIRM_NOT_PROD=yes, and that cloud must already hold
/// the named transformations wm_v1_w* (ops/watermark/provision.mjs) and wm_v2_w* for RC-08. Otherwise they are skipped.
/// Synthetic fixtures only. Every URL is fresh (new public id), because the CDN caches earlier answers and would hide a refusal.
/// </summary>
public sealed class RealCloudinaryWatermarkTests : IAsyncLifetime
{
    private static readonly string? CloudName = Environment.GetEnvironmentVariable("CLOUDINARY_SPIKE_CLOUD_NAME");
    private static readonly string? ApiKey = Environment.GetEnvironmentVariable("CLOUDINARY_SPIKE_API_KEY");
    private static readonly string? ApiSecret = Environment.GetEnvironmentVariable("CLOUDINARY_SPIKE_API_SECRET");
    private static readonly bool Enabled =
        !string.IsNullOrWhiteSpace(CloudName) && !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiSecret)
        && Environment.GetEnvironmentVariable("SPIKE_CONFIRM_NOT_PROD") == "yes"
        && !string.Equals(CloudName, Environment.GetEnvironmentVariable("CLOUDINARY_PROD_CLOUD_NAME"), StringComparison.OrdinalIgnoreCase);

    public sealed class RealFactAttribute : FactAttribute
    {
        public RealFactAttribute() { if (!Enabled) Skip = "Needs the separate test Cloudinary cloud (CLOUDINARY_SPIKE_*)."; }
    }

    public sealed class RealTheoryAttribute : TheoryAttribute
    {
        public RealTheoryAttribute() { if (!Enabled) Skip = "Needs the separate test Cloudinary cloud (CLOUDINARY_SPIKE_*)."; }
    }

    private readonly string _folder = $"hudhudnest-it/{Guid.NewGuid():N}";
    private readonly List<string> _publicIds = [];
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private CloudinaryMediaStorageService? _storage;
    private CloudinaryImageDeliveryService? _delivery;
    private Cloudinary? _admin;

    public Task InitializeAsync()
    {
        if (!Enabled) return Task.CompletedTask;
        (_storage, _delivery) = Build("v1");
        _admin = new Cloudinary(new Account(CloudName, ApiKey, ApiSecret));
        return Task.CompletedTask;
    }

    // Leaves nothing behind: every asset of this run is removed (through the product's own delete path first).
    public async Task DisposeAsync()
    {
        if (!Enabled || _storage is null) return;
        foreach (var id in _publicIds.ToArray())
        {
            try { await _storage.DeleteImageAsync(id); } catch { /* verified below */ }
        }
        foreach (var t in new[] { "authenticated", "upload", "private" })
        {
            try { await _admin!.DeleteResourcesAsync(new DelResParams { Prefix = _folder, Type = t }); } catch { /* best effort */ }
        }
        _http.Dispose();
    }

    private static (CloudinaryMediaStorageService, CloudinaryImageDeliveryService) Build(string version, bool autoFormat = true)
    {
        var cloud = Options.Create(new CloudinaryOptions { CloudName = CloudName!, ApiKey = ApiKey!, ApiSecret = ApiSecret! });
        var delivery = new ImageDeliveryOptions { Enabled = true, WatermarkVersion = version, AutoFormat = autoFormat };
        var monitor = new Monitor<ImageDeliveryOptions>(delivery);
        return (new CloudinaryMediaStorageService(cloud, new HttpClient(), monitor), new CloudinaryImageDeliveryService(cloud, monitor));
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Media", "Fixtures", name);

    private async Task<(string Stored, string PublicId)> UploadAsync(string fixture, CloudinaryMediaStorageService? storage = null)
    {
        await using var fs = File.OpenRead(Fixture(fixture));
        var result = await (storage ?? _storage!).UploadListingImageAsync(fs, fixture, "image/jpeg", _folder);
        Assert.True(result.Succeeded, result.ErrorMessage);
        _publicIds.Add(result.PublicId!);
        return (result.Url!, result.PublicId!);
    }

    private async Task<(HttpStatusCode Status, byte[] Body, string? Type)> GetAsync(string url, string accept = "image/jpeg")
    {
        using var req = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", accept);
        using var res = await _http.SendAsync(req);
        return (res.StatusCode, await res.Content.ReadAsByteArrayAsync(), res.Content.Headers.ContentType?.MediaType);
    }

    private static (int W, int H) Size(byte[] body, string? type)
    {
        var s = ImageHeaderReader.TryRead(new MemoryStream(body), type ?? "image/jpeg");
        Assert.NotNull(s);
        return s!.Value;
    }

    [RealFact(DisplayName = "RC-01 upload stores an authenticated original, with no signature in the stored reference")]
    public async Task Upload_StoresAuthenticatedReference_WithoutSignature()
    {
        var (stored, publicId) = await UploadAsync("orient-1.jpg");
        Assert.Contains("/image/authenticated/", stored);
        Assert.DoesNotContain("s--", stored);
        Assert.True(_delivery!.IsManaged(stored));
        Assert.StartsWith(_folder, publicId);
    }

    [RealFact(DisplayName = "RC-02 the stored reference (original, unsigned) is refused with 401")]
    public async Task UnsignedOriginal_Is401()
    {
        var (stored, _) = await UploadAsync("orient-1.jpg");
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(stored)).Status);
    }

    [RealFact(DisplayName = "RC-03 the signed delivery URL opens, and the eager 480 derivative is ready at once")]
    public async Task SignedDelivery_Opens()
    {
        var (stored, publicId) = await UploadAsync("orient-1.jpg");
        var r = await GetAsync(_delivery!.GetUrl(stored, publicId, 480)!);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.StartsWith("image/", r.Type);
        Assert.True(Size(r.Body, r.Type).W <= 480);
    }

    [RealFact(DisplayName = "RC-04 tampered signature, unsigned delivery path, edited size and dropped watermark are refused")]
    public async Task TamperedUrls_AreRefused()
    {
        var (stored, publicId) = await UploadAsync("orient-1.jpg");
        var url = _delivery!.GetUrl(stored, publicId, 800)!;

        var badSig = System.Text.RegularExpressions.Regex.Replace(url, "s--[A-Za-z0-9_-]{8}--", "s--AAAAAAAA--");
        var unsigned = System.Text.RegularExpressions.Regex.Replace(url, "/s--[A-Za-z0-9_-]{8}--/", "/");
        var otherSize = url.Replace("t_wm_v1_w800", "t_wm_v1_w1920");
        var noWatermark = url.Replace("t_wm_v1_w800", "c_limit,w_800");
        var plainOriginal = url.Replace("t_wm_v1_w800/f_auto,q_auto/", "");

        // A tamper that changes nothing would make this test pass or fail for the wrong reason.
        foreach (var changed in new[] { badSig, unsigned, otherSize, noWatermark, plainOriginal }) Assert.NotEqual(url, changed);

        foreach (var (name, bad) in new[] { (nameof(badSig), badSig), (nameof(unsigned), unsigned), (nameof(otherSize), otherSize), (nameof(noWatermark), noWatermark), (nameof(plainOriginal), plainOriginal) })
        {
            var status = (await GetAsync(bad)).Status;
            Assert.True(status == HttpStatusCode.Unauthorized, $"{name} answered {(int)status}, expected 401");
        }
    }

    [RealTheory(DisplayName = "RC-05 every approved width is delivered, JPEG and WebP, and never wider than requested")]
    [InlineData(480)]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    public async Task EachApprovedWidth_IsDelivered(int width)
    {
        var (stored, publicId) = await UploadAsync("orient-1.jpg");
        var url = _delivery!.GetUrl(stored, publicId, width)!;

        var jpeg = await GetAsync(url, "image/jpeg");
        var webp = await GetAsync(url, "image/webp,image/*");
        Assert.Equal(HttpStatusCode.OK, jpeg.Status);
        Assert.Equal(HttpStatusCode.OK, webp.Status);
        Assert.Equal("image/jpeg", jpeg.Type);
        Assert.Equal("image/webp", webp.Type);
        // The 800px fixture is smaller than 1280/1920, and the transformation is c_limit: no upscaling.
        Assert.True(Size(jpeg.Body, jpeg.Type).W <= Math.Min(width, 800));
    }

    [RealTheory(DisplayName = "RC-06 EXIF orientation 1..8 comes out upright (4:5 and 5:4 swap as expected)")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task ExifOrientation_IsApplied(int orientation)
    {
        var (stored, publicId) = await UploadAsync($"orient-{orientation}.jpg");
        var r = await GetAsync(_delivery!.GetUrl(stored, publicId, 800)!);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        var (w, h) = Size(r.Body, r.Type);
        if (orientation <= 4) Assert.True(w > h, $"orientation {orientation}: {w}x{h}");
        else Assert.True(h > w, $"orientation {orientation}: {w}x{h}");
    }

    [RealFact(DisplayName = "RC-07 the delivered derivative carries no GPS or camera metadata")]
    public async Task Derivative_HasNoGpsOrExif()
    {
        var (stored, publicId) = await UploadAsync("with-gps.jpg");
        var r = await GetAsync(_delivery!.GetUrl(stored, publicId, 1280)!);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        var text = Encoding.Latin1.GetString(r.Body);
        Assert.DoesNotContain("Exif", text);
        Assert.DoesNotContain("TestCam", text);
        Assert.DoesNotContain("<x:xmpmeta", text);
    }

    [RealFact(DisplayName = "RC-08 a new watermark version (wm_v2) serves the same photo without re-upload, v1 URLs keep working")]
    public async Task NewWatermarkVersion_NeedsNoReupload()
    {
        var (stored, publicId) = await UploadAsync("orient-1.jpg");
        var (_, v2) = Build("v2");
        var v1Url = _delivery!.GetUrl(stored, publicId, 800)!;
        var v2Url = v2.GetUrl(stored, publicId, 800)!;
        Assert.Contains("t_wm_v2_w800", v2Url);
        var a = await GetAsync(v1Url);
        var b = await GetAsync(v2Url);
        Assert.Equal(HttpStatusCode.OK, a.Status);
        Assert.Equal(HttpStatusCode.OK, b.Status);
        Assert.NotEqual(a.Body, b.Body);              // different logo opacity: a genuinely different derivative
        Assert.Equal(a.Body, (await GetAsync(v1Url)).Body); // v1 unchanged
    }

    [RealTheory(DisplayName = "RC-09 PNG and WebP uploads are accepted and delivered")]
    [InlineData("plain.png", "image/png")]
    [InlineData("plain.webp", "image/webp")]
    public async Task OtherFormats_AreDelivered(string fixture, string contentType)
    {
        await using var fs = File.OpenRead(Fixture(fixture));
        var up = await _storage!.UploadListingImageAsync(fs, fixture, contentType, _folder);
        Assert.True(up.Succeeded, up.ErrorMessage);
        _publicIds.Add(up.PublicId!);
        var r = await GetAsync(_delivery!.GetUrl(up.Url, up.PublicId, 800)!);
        Assert.Equal(HttpStatusCode.OK, r.Status);
    }

    [RealFact(DisplayName = "RC-10 a corrupt file is rejected and leaves no asset behind")]
    public async Task CorruptFile_IsRejected()
    {
        await using var fs = File.OpenRead(Fixture("corrupt.jpg"));
        var up = await _storage!.UploadListingImageAsync(fs, "corrupt.jpg", "image/jpeg", _folder);
        Assert.False(up.Succeeded);
        Assert.Null(up.Url);
        var list = await _admin!.ListResourcesAsync(new ListResourcesByPrefixParams { Prefix = _folder, Type = "authenticated", MaxResults = 10 });
        Assert.Empty(list.Resources ?? []);
    }

    [RealFact(DisplayName = "RC-11 a missing named transformation fails the upload; no unprotected original is stored")]
    public async Task MissingNamedTransformation_FailsUpload_AndStoresNothing()
    {
        var (missing, _) = Build("v9");
        await using var fs = File.OpenRead(Fixture("orient-1.jpg"));
        var up = await missing.UploadListingImageAsync(fs, "orient-1.jpg", "image/jpeg", _folder);
        Assert.False(up.Succeeded);
        foreach (var type in new[] { "authenticated", "upload", "private" })
        {
            var list = await _admin!.ListResourcesAsync(new ListResourcesByPrefixParams { Prefix = _folder, Type = type, MaxResults = 10 });
            Assert.Empty(list.Resources ?? []);
        }
    }

    [RealFact(DisplayName = "RC-12 delete removes the asset from the provider (verified through the Admin API)")]
    public async Task Delete_RemovesTheAsset()
    {
        var (_, publicId) = await UploadAsync("orient-1.jpg");
        await _storage!.DeleteImageAsync(publicId);
        var res = await _admin!.GetResourceAsync(new GetResourceParams(publicId) { Type = "authenticated" });
        Assert.True(res.StatusCode == HttpStatusCode.NotFound || res.Error is not null, "asset still exists");
        _publicIds.Remove(publicId);
    }

    [RealFact(DisplayName = "RC-13 deleting an asset that does not exist is not an error (idempotent)")]
    public async Task Delete_Missing_IsIdempotent()
        => await _storage!.DeleteImageAsync($"{_folder}/does-not-exist");

    [RealFact(DisplayName = "RC-14 srcset from the API contains only signed, watermarked URLs")]
    public async Task SrcSet_IsSignedAndWatermarkedOnly()
    {
        var (stored, publicId) = await UploadAsync("orient-1.jpg");
        var srcset = _delivery!.GetSrcSet(stored, publicId);
        Assert.NotNull(srcset);
        var urls = System.Text.RegularExpressions.Regex.Split(srcset!, @",\s+(?=https://)").Select(p => p.Trim().Split(' ')[0]).ToArray();
        Assert.Equal(4, urls.Length);
        foreach (var u in urls)
        {
            Assert.Matches("/s--[A-Za-z0-9_-]{8}--/t_wm_v1_w(480|800|1280|1920)/", u);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(u)).Status);
        }
    }

    [RealFact(DisplayName = "RC-15 the social publishing URL is a signed watermarked JPEG that a crawler without Accept negotiation can fetch")]
    public async Task PublishingUrl_IsAJpegACrawlerCanFetch()
    {
        var (stored, _) = await UploadAsync("plain.png");
        var url = _delivery!.GetPublishingUrl(stored);
        Assert.NotNull(url);
        Assert.Contains("/t_wm_v1_w1280/f_jpg,q_auto/", url);
        var r = await GetAsync(url!, accept: "*/*");
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal("image/jpeg", r.Type);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(url!.Replace("f_jpg,q_auto", "f_png"))).Status);
    }

    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
