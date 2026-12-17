using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Configuration;

namespace HudhudNestApi.Architecture.Tests.Api;

/// <summary>
/// Watermark delivery, design A' (2026-12-17). These guards keep the rule "a photo reaches a client only as a
/// watermarked, signed derivative" from eroding as code is added.
/// </summary>
public sealed class ImageDeliveryGuardTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HudhudNestApi.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static IEnumerable<string> ProductionSources(string project)
        => Directory.EnumerateFiles(Path.Combine(RepoRoot(), project), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"));

    [Fact(DisplayName = "Every production PropertyMapper.ToDto call passes the image delivery service")]
    public void PropertyMapper_callers_pass_the_delivery_service()
    {
        var offenders = new List<string>();
        foreach (var project in new[] { "HudhudNestApi", "HudhudNestApi.Application", "HudhudNestApi.Infrastructure" })
            foreach (var file in ProductionSources(project))
            {
                if (file.EndsWith("PropertyMapper.cs")) continue;
                var text = File.ReadAllText(file, Encoding.UTF8);
                foreach (Match m in Regex.Matches(text, @"PropertyMapper\.ToDto\(([^;]*?)\)\s*[;)\.,]"))
                    if (!m.Groups[1].Value.Contains("images:"))
                        offenders.Add($"{Path.GetRelativePath(RepoRoot(), file)}: {m.Value.Trim()}");
            }
        Assert.True(offenders.Count == 0, "These calls leave the stored photo URLs unresolved:\n" + string.Join("\n", offenders));
    }

    [Fact(DisplayName = "Listing photo uploads use UploadListingImageAsync, never the plain public upload")]
    public void Listing_photo_handlers_use_the_listing_upload()
    {
        var offenders = new[]
        {
            "HudhudNestApi.Application/Listings/Commands/UploadPropertyImages/UploadPropertyImagesCommandHandler.cs",
            "HudhudNestApi.Application/ShortStay/Commands/AddShortStayListingPhotos/AddShortStayListingPhotosCommandHandler.cs"
        }.Where(f => File.ReadAllText(Path.Combine(RepoRoot(), f), Encoding.UTF8).Contains("_storage.UploadImageAsync("))
         .ToList();
        Assert.True(offenders.Count == 0, "Plain public upload used for listing photos: " + string.Join(", ", offenders));
    }

    [Fact(DisplayName = "No code overwrites a stored original (Overwrite = true) in the media layer")]
    public void No_original_is_overwritten()
    {
        var offenders = ProductionSources("HudhudNestApi.Infrastructure")
            .Where(f => f.Contains($"{Path.DirectorySeparatorChar}Media{Path.DirectorySeparatorChar}"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f, Encoding.UTF8), @"Overwrite\s*=\s*true"))
            .Select(f => Path.GetRelativePath(RepoRoot(), f)).ToList();
        Assert.True(offenders.Count == 0, "Overwrite = true found in: " + string.Join(", ", offenders));
    }

    [Fact(DisplayName = "The image delivery service never exposes a way to sign or return an original")]
    public void Delivery_interface_has_no_original_member()
    {
        var names = typeof(IImageDeliveryService).GetMethods().Select(m => m.Name.ToLowerInvariant()).ToList();
        Assert.DoesNotContain(names, n => n.Contains("original") || n.Contains("raw") || n.Contains("download"));
    }

    // ---- the output guard ----

    private sealed class Fake : IImageDeliveryService
    {
        public IReadOnlyList<int> Widths => new[] { 480, 800, 1280, 1920 };
        public bool IsManaged(string? u) => u?.Contains("/image/authenticated/") == true && u?.Contains("/t_wm_") != true;
        public string? GetUrl(string? u, string? pid, int w) => IsManaged(u) ? (pid == "broken" || u!.Contains("broken") ? null : $"https://cdn/signed/t_wm_v1_w{w}") : u;
        public string? GetSrcSet(string? u, string? pid) => null;
        public string? GetPublishingUrl(string? u) => null;
    }

    private static string Serialize(object value)
    {
        var options = new JsonSerializerOptions();
        options.Converters.Add(new ManagedImageUrlJsonConverter(new Fake()));
        return JsonSerializer.Serialize(value, options);
    }

    [Fact]
    public void Output_guard_replaces_a_stored_authenticated_reference_with_its_delivery_url()
    {
        var json = Serialize(new { image = "https://res.cloudinary.com/c/image/authenticated/v1766000000/a/b.jpg", title = "x" });
        Assert.DoesNotContain("authenticated/v1766000000", json);
        Assert.Contains("t_wm_v1_w800", json);
    }

    [Fact]
    public void Output_guard_leaves_other_strings_and_delivery_urls_alone()
    {
        var delivery = "https://res.cloudinary.com/c/image/authenticated/s--ab--/t_wm_v1_w800/v1/a/b.jpg";
        var legacy = "https://res.cloudinary.com/c/image/upload/v1/a/b.jpg";
        var json = Serialize(new { delivery, legacy, text = "plain" });
        Assert.Contains(delivery, json);
        Assert.Contains(legacy, json);
        Assert.Contains("plain", json);
    }

    [Fact]
    public void Output_guard_writes_null_rather_than_the_reference_when_it_cannot_sign()
    {
        var json = Serialize(new { image = "https://res.cloudinary.com/c/image/authenticated/v1766000000/broken/b.jpg" });
        Assert.Equal("{\"image\":null}", json);
    }

    [Fact]
    public void Output_guard_round_trips_strings_when_reading()
    {
        var options = new JsonSerializerOptions();
        options.Converters.Add(new ManagedImageUrlJsonConverter(new Fake()));
        Assert.Equal("a", JsonSerializer.Deserialize<string>("\"a\"", options));
    }
}
