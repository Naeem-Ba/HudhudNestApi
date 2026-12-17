using Microsoft.Extensions.Options;
using HudhudNestApi.Infrastructure.Media;

namespace HudhudNestApi.Infrastructure.Tests.Media;

/// <summary>Watermark design A' (2026-12-17): delivery URLs of authenticated photos. Fake credentials only.</summary>
public sealed class ImageDeliveryServiceTests
{
    private const string Cloud = "democloud";
    private const string PublicId = "staging/hudhudnest/properties/abc/images/xyz123";
    private const string StoredAuthenticated = "https://res.cloudinary.com/democloud/image/authenticated/v1766000000/" + PublicId + ".jpg";
    private const string LegacyUpload = "https://res.cloudinary.com/democloud/image/upload/v1766000000/" + PublicId + ".jpg";

    private static CloudinaryImageDeliveryService Create(Action<ImageDeliveryOptions>? configure = null)
    {
        var delivery = new ImageDeliveryOptions { Enabled = true };
        configure?.Invoke(delivery);
        return new CloudinaryImageDeliveryService(
            Options.Create(new CloudinaryOptions { CloudName = Cloud, ApiKey = "123456789012345", ApiSecret = "fake_secret_for_tests_only_0000" }),
            new StaticMonitor<ImageDeliveryOptions>(delivery));
    }

    private static string WithoutQuery(string url) => url.Split('?')[0];

    // Reference values produced by Cloudinary's own Node SDK with the same fake credentials (signature included).
    [Fact]
    public void Signed_url_matches_the_provider_sdk_reference_for_800_with_auto_format()
    {
        var url = Create().GetUrl(StoredAuthenticated, PublicId, 800);
        Assert.Equal(
            "https://res.cloudinary.com/democloud/image/authenticated/s--My1MBfjq--/t_wm_v1_w800/f_auto,q_auto/v1/" + PublicId + ".jpg",
            WithoutQuery(url!));
    }

    [Fact]
    public void Signed_url_matches_the_provider_sdk_reference_for_480_without_auto_format()
    {
        var url = Create(o => o.AutoFormat = false).GetUrl(StoredAuthenticated, PublicId, 480);
        Assert.Equal(
            "https://res.cloudinary.com/democloud/image/authenticated/s--JnZPQxyu--/t_wm_v1_w480/v1/" + PublicId + ".jpg",
            WithoutQuery(url!));
    }

    [Fact]
    public void Publishing_url_is_a_signed_watermarked_jpeg_and_matches_the_provider_sdk_reference()
    {
        var url = Create().GetPublishingUrl(StoredAuthenticated);
        Assert.Equal(
            "https://res.cloudinary.com/democloud/image/authenticated/s--HWeXvXY7--/t_wm_v1_w1280/f_jpg,q_auto/v1/" + PublicId + ".jpg",
            WithoutQuery(url!));
    }

    [Fact]
    public void Publishing_url_is_null_for_legacy_photos_and_for_finished_delivery_urls()
    {
        var svc = Create();
        Assert.Null(svc.GetPublishingUrl(LegacyUpload));
        Assert.Null(svc.GetPublishingUrl(null));
        Assert.Null(svc.GetPublishingUrl(svc.GetUrl(StoredAuthenticated, PublicId, 800)));
    }

    [Theory]
    [InlineData(1, 480)]
    [InlineData(480, 480)]
    [InlineData(481, 800)]
    [InlineData(800, 800)]
    [InlineData(1000, 1280)]
    [InlineData(1920, 1920)]
    [InlineData(5000, 1920)]
    public void Requested_width_snaps_to_an_approved_width(int requested, int expected)
        => Assert.Equal(expected, CloudinaryImageDeliveryService.NearestWidth(requested));

    [Fact]
    public void Every_issued_url_carries_the_watermark_transformation_and_a_signature()
    {
        var svc = Create();
        foreach (var requested in new[] { 0, 100, 480, 700, 800, 1200, 1280, 1900, 1920, 99999 })
        {
            var url = svc.GetUrl(StoredAuthenticated, PublicId, requested)!;
            Assert.Contains("/image/authenticated/s--", url);
            Assert.Matches("/t_wm_v1_w(480|800|1280|1920)/", url);
        }
    }

    [Fact]
    public void Srcset_lists_all_four_approved_widths_and_each_entry_is_a_watermarked_signed_url()
    {
        var set = Create().GetSrcSet(StoredAuthenticated, PublicId)!;
        var entries = set.Split(", ");
        Assert.Equal(4, entries.Length);
        Assert.Collection(entries,
            e => Assert.EndsWith(" 480w", e), e => Assert.EndsWith(" 800w", e),
            e => Assert.EndsWith(" 1280w", e), e => Assert.EndsWith(" 1920w", e));
        Assert.All(entries, e => { Assert.Contains("/t_wm_v1_w", e); Assert.Contains("/s--", e); });
    }

    [Fact]
    public void A_legacy_public_upload_is_returned_as_stored_and_has_no_srcset_until_migrated()
    {
        var svc = Create();
        Assert.Equal(LegacyUpload, svc.GetUrl(LegacyUpload, PublicId, 800));
        Assert.Null(svc.GetSrcSet(LegacyUpload, PublicId));
        Assert.False(svc.IsManaged(LegacyUpload));
    }

    [Fact]
    public void A_stored_authenticated_reference_is_managed_and_is_never_returned_as_it_is()
    {
        var svc = Create();
        Assert.True(svc.IsManaged(StoredAuthenticated));
        Assert.NotEqual(StoredAuthenticated, svc.GetUrl(StoredAuthenticated, PublicId, 1280));
    }

    [Fact]
    public void A_delivery_url_is_not_resolved_a_second_time()
    {
        var svc = Create();
        var delivered = svc.GetUrl(StoredAuthenticated, PublicId, 800)!;
        Assert.False(svc.IsManaged(delivered));
        Assert.Equal(delivered, svc.GetUrl(delivered, PublicId, 1920));
    }

    [Fact]
    public void A_managed_photo_without_a_usable_public_id_yields_null_never_the_original()
    {
        var svc = Create();
        Assert.Null(svc.GetUrl("https://res.cloudinary.com/democloud/image/authenticated/noversion.jpg", null, 800));
        Assert.Null(svc.GetSrcSet("https://res.cloudinary.com/democloud/image/authenticated/noversion.jpg", ""));
    }

    [Fact]
    public void The_public_id_is_read_from_the_stored_url_when_only_the_url_is_known()
    {
        var svc = Create();
        Assert.Equal(WithoutQuery(svc.GetUrl(StoredAuthenticated, PublicId, 800)!), WithoutQuery(svc.GetUrl(StoredAuthenticated, null, 800)!));
    }

    [Theory]
    [InlineData("https://res.cloudinary.com/c/image/authenticated/v1766000000/a/b/c.jpg", "a/b/c")]
    [InlineData("https://res.cloudinary.com/c/image/authenticated/s--AbC_-1x--/v1766000000/a/b/c.webp?x=1", "a/b/c")]
    [InlineData("https://res.cloudinary.com/c/image/authenticated/v1766000000/v2/folder/c.jpg", "v2/folder/c")]
    [InlineData("https://res.cloudinary.com/c/image/upload/v1766000000/a/c.jpg", null)]
    [InlineData("https://res.cloudinary.com/c/image/authenticated/c.jpg", null)]
    [InlineData("", null)]
    public void Public_id_parsing(string url, string? expected)
        => Assert.Equal(expected, CloudinaryImageDeliveryService.PublicIdFromUrl(url));

    [Theory]
    [InlineData("")]
    [InlineData("v 1")]
    [InlineData("v1/../x")]
    [InlineData("abcdefghijklmnopqrstuvwxyz")]
    public void An_invalid_watermark_version_issues_no_url(string version)
        => Assert.Null(Create(o => o.WatermarkVersion = version).GetUrl(StoredAuthenticated, PublicId, 800));

    [Fact]
    public void Changing_the_watermark_version_changes_every_url_without_touching_the_stored_reference()
    {
        var v1 = Create().GetUrl(StoredAuthenticated, PublicId, 800);
        var v2 = Create(o => o.WatermarkVersion = "v2").GetUrl(StoredAuthenticated, PublicId, 800);
        Assert.Contains("t_wm_v1_w800", v1);
        Assert.Contains("t_wm_v2_w800", v2);
        Assert.NotEqual(v1, v2);
    }

    [Fact]
    public void The_interface_offers_no_member_that_could_return_an_original()
    {
        var members = typeof(HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService).GetMembers()
            .Select(m => m.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "GetPublishingUrl", "GetSrcSet", "GetUrl", "IsManaged", "Widths", "get_Widths" }.OrderBy(n => n), members);
    }

    [Theory]
    [InlineData("https://res.cloudinary.com/c/image/authenticated/s--abcd1234--/v1766000000/a/b.jpg", "https://res.cloudinary.com/c/image/authenticated/v1766000000/a/b.jpg")]
    [InlineData("https://res.cloudinary.com/c/image/authenticated/v1766000000/a/b.jpg", "https://res.cloudinary.com/c/image/authenticated/v1766000000/a/b.jpg")]
    public void The_signature_of_an_upload_response_url_is_removed_before_it_is_stored(string input, string expected)
        => Assert.Equal(expected, CloudinaryMediaStorageService.StripSignature(input));

    [Theory]
    [InlineData("see https://res.cloudinary.com/democloud/image/authenticated/v1766000000/a/b.jpg thanks")]          // text that merely contains one
    [InlineData("https://res.cloudinary.com/othercloud/image/authenticated/v1766000000/a/b.jpg")]                     // another cloud
    [InlineData("https://res.cloudinary.com/democloud/image/authenticated/v1766000000/a b.jpg")]                      // whitespace
    [InlineData("http://res.cloudinary.com/democloud/image/authenticated/v1766000000/a/b.jpg")]                       // not https
    [InlineData("https://evil.example/https://res.cloudinary.com/democloud/image/authenticated/v1766000000/a/b.jpg")] // embedded
    public void Only_a_bare_authenticated_url_of_this_cloud_is_managed(string text)
    {
        var svc = Create();
        Assert.False(svc.IsManaged(text));
        Assert.Equal(text, svc.GetUrl(text, null, 800)); // passed through untouched, never "signed"
    }

    [Fact]
    public void PERF_01_signing_a_page_of_cards_is_cheap()
    {
        var svc = Create();
        _ = svc.GetUrl(StoredAuthenticated, PublicId, 800); // warm up
        const int pages = 500, cardsPerPage = 40;           // 20,000 signed URLs
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var p = 0; p < pages; p++)
            for (var c = 0; c < cardsPerPage; c++)
                Assert.NotNull(svc.GetUrl(StoredAuthenticated, PublicId, 800));
        sw.Stop();
        // Budget, not a benchmark: a 40-card page must add well under 50 ms to a response even on a slow CI machine.
        Assert.True(sw.Elapsed.TotalMilliseconds / pages < 50, $"{sw.Elapsed.TotalMilliseconds / pages:F1} ms per 40-card page");
    }

    private sealed class ListLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public List<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add(formatter(state, exception) + (exception?.ToString() ?? string.Empty));
    }

    [Fact]
    public void SEC_LOG_01_failure_paths_log_no_signature_secret_or_url_and_never_fall_back_to_the_original()
    {
        var logger = new ListLogger<CloudinaryImageDeliveryService>();
        var delivery = new ImageDeliveryOptions { Enabled = true, WatermarkVersion = "bad version!" };
        var svc = new CloudinaryImageDeliveryService(
            Options.Create(new CloudinaryOptions { CloudName = Cloud, ApiKey = "123456789012345", ApiSecret = "fake_secret_for_tests_only_0000" }),
            new StaticMonitor<ImageDeliveryOptions>(delivery), logger);

        Assert.Null(svc.GetUrl(StoredAuthenticated, PublicId, 800));      // cannot sign: null, not the stored reference
        Assert.Null(svc.GetSrcSet(StoredAuthenticated, PublicId));
        Assert.Null(svc.GetPublishingUrl(StoredAuthenticated));

        Assert.NotEmpty(logger.Lines);
        foreach (var line in logger.Lines)
        {
            Assert.DoesNotContain("s--", line);
            Assert.DoesNotContain("fake_secret_for_tests_only_0000", line);
            Assert.DoesNotContain("123456789012345", line);
            Assert.DoesNotContain("res.cloudinary.com", line);
            Assert.DoesNotContain(PublicId, line);
        }
    }

    private sealed class StaticMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
