using Microsoft.Extensions.Options;
using HudhudNestApi.Infrastructure.Media;
using HudhudNestApi.Infrastructure.Tests.Media.Fakes;

namespace HudhudNestApi.Infrastructure.Tests.Media;

/// <summary>
/// Upload and delete of listing photos (MS-xx), in CI: the real storage service and the real Cloudinary SDK against a local
/// stand-in of the provider. The opt-in RealCloudinaryWatermarkTests (RC-xx) prove the same paths against the real test cloud.
/// </summary>
public sealed class CloudinaryMediaStorageFakeProviderTests : IDisposable
{
    private readonly FakeCloudinaryProvider _provider = new();
    private readonly HttpClient _http = new();

    public void Dispose() { _provider.Dispose(); _http.Dispose(); }

    private CloudinaryMediaStorageService Service(bool enabled = true, string version = "v1", string? baseAddress = null)
        => new(Options.Create(new CloudinaryOptions { CloudName = FakeCloudinaryProvider.Cloud, ApiKey = "123456789012345", ApiSecret = "fake_secret_for_tests_only_0000" }),
               _http, new Monitor(new ImageDeliveryOptions { Enabled = enabled, WatermarkVersion = version }), baseAddress ?? _provider.BaseAddress);

    private static MemoryStream Jpeg() => new(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Media", "Fixtures", "orient-1.jpg")));

    [Fact(DisplayName = "MS-01 with the flag on a listing photo is stored authenticated, with metadata stripped and the watermark derivative made at once; the stored URL has no signature")]
    public async Task Upload_FlagOn_StoresAnAuthenticatedOriginal()
    {
        var result = await Service().UploadListingImageAsync(Jpeg(), "a.jpg", "image/jpeg", "properties/1");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains("/image/authenticated/", result.Url);
        Assert.DoesNotContain("/s--", result.Url);
        var fields = Assert.Single(_provider.UploadFields);
        Assert.Equal("authenticated", fields["type"]);
        Assert.Equal("false", fields["overwrite"]);
        Assert.Contains("wm_v1_w480", fields["eager"]);
        Assert.Equal("false", fields["eager_async"]);
        Assert.Contains("force_strip", fields["transformation"]);
    }

    [Fact(DisplayName = "MS-02 with the flag off a listing photo is stored exactly as before (public, no eager derivative)")]
    public async Task Upload_FlagOff_IsAsBefore()
    {
        var result = await Service(enabled: false).UploadListingImageAsync(Jpeg(), "a.jpg", "image/jpeg", "properties/1");
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Contains("/image/upload/", result.Url);
        var fields = Assert.Single(_provider.UploadFields);
        Assert.False(fields.ContainsKey("eager"));
        Assert.NotEqual("authenticated", fields.GetValueOrDefault("type"));
    }

    [Fact(DisplayName = "MS-03 an invalid watermark version refuses the upload before anything reaches the provider")]
    public async Task Upload_InvalidVersion_IsRefused()
    {
        var result = await Service(version: "../x").UploadListingImageAsync(Jpeg(), "a.jpg", "image/jpeg", "properties/1");
        Assert.False(result.Succeeded);
        Assert.Empty(_provider.Calls);
    }

    [Fact(DisplayName = "MS-04 a provider refusal (for example a missing named transformation) fails the upload with its message")]
    public async Task Upload_ProviderRefusal_Fails()
    {
        _provider.UploadBehavior = _ => (400, "Invalid transformation wm_v1_w480");
        var result = await Service().UploadListingImageAsync(Jpeg(), "a.jpg", "image/jpeg", "properties/1");
        Assert.False(result.Succeeded);
        Assert.Contains("Invalid transformation", result.ErrorMessage);
    }

    [Fact(DisplayName = "MS-05 an unreachable provider is reported as a failed upload with the standard message, not as an exception")]
    public async Task Upload_ProviderDown_Fails()
    {
        var down = new FakeCloudinaryProvider();
        var address = down.BaseAddress;
        down.Dispose();
        var result = await Service(baseAddress: address).UploadListingImageAsync(Jpeg(), "a.jpg", "image/jpeg", "properties/1");
        Assert.False(result.Succeeded);
        Assert.Equal(CloudinaryMediaStorageService.ProviderUnavailableMessage, result.ErrorMessage);
    }

    [Fact(DisplayName = "MS-06 if the provider returns a signature shape the stripper does not know, the signed original is never stored: the asset is removed and the upload fails")]
    public async Task Upload_UnexpectedSignatureShape_IsRefused()
    {
        _provider.OddSignature = true;
        var result = await Service().UploadListingImageAsync(Jpeg(), "a.jpg", "image/jpeg", "properties/1");
        Assert.False(result.Succeeded);
        Assert.Contains(_provider.Calls, c => c.StartsWith("destroy:authenticated:", StringComparison.Ordinal));
        Assert.Empty(_provider.Assets);
    }

    [Fact(DisplayName = "MS-07 delete removes an authenticated original first, falls back to a public legacy copy, and is not an error when nothing exists")]
    public async Task Delete_TriesBothTypes()
    {
        var service = Service();
        _provider.Assets[("authenticated", "p/a")] = [1];
        await service.DeleteImageAsync("p/a");
        Assert.Empty(_provider.Assets);
        Assert.Equal(["destroy:authenticated:p/a"], _provider.Calls);

        _provider.Calls.Clear();
        _provider.Assets[("upload", "p/b")] = [1];
        await service.DeleteImageAsync("p/b");
        Assert.Empty(_provider.Assets);
        Assert.Equal(["destroy:authenticated:p/b", "destroy:upload:p/b"], _provider.Calls);

        await service.DeleteImageAsync("p/none");   // neither exists: idempotent
        await Assert.ThrowsAsync<ArgumentException>(() => service.DeleteImageAsync(" "));
    }

    [Fact(DisplayName = "MS-08 a provider failure while deleting is raised, so the caller keeps its record of a file that still exists")]
    public async Task Delete_ProviderFailure_IsRaised()
    {
        _provider.DestroyAnswersError = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().DeleteImageAsync("p/a"));
    }

    private sealed class Monitor(ImageDeliveryOptions value) : IOptionsMonitor<ImageDeliveryOptions>
    {
        public ImageDeliveryOptions CurrentValue => value;
        public ImageDeliveryOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<ImageDeliveryOptions, string?> listener) => null;
    }
}
