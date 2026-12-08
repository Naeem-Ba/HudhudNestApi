using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Site;

public enum SiteSocialPlatform
{
    Facebook = 1,
    Instagram = 2,
    TikTok = 3,
    YouTube = 4,
    X = 5,
}

/// <summary>
/// One official HudhudNest social account shown in the site footer. One row per platform. Nothing is seeded: a link
/// appears only after an administrator enters it and turns it on, so the site can never show an invented account.
/// </summary>
public sealed class SiteSocialLink : AuditableEntity
{
    public const int UrlMaxLength = 300;

    private SiteSocialLink() { }

    public SiteSocialPlatform Platform { get; private set; }
    public string Url { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public int SortOrder { get; private set; }

    public static SiteSocialLink Create(SiteSocialPlatform platform, string url, bool isActive, int sortOrder, Guid? actorUserId, DateTime utcNow)
    {
        var link = new SiteSocialLink { Platform = platform, CreatedAt = utcNow };
        link.Update(url, isActive, sortOrder, actorUserId, utcNow);
        return link;
    }

    public void Update(string url, bool isActive, int sortOrder, Guid? actorUserId, DateTime utcNow)
    {
        if (!TryNormalize(Platform, url, out var normalized))
            throw new DomainException("رابط الحساب غير صالح لهذه المنصة.");
        Url = normalized;
        IsActive = isActive;
        SortOrder = sortOrder;
        UpdatedByUserId = actorUserId;
        UpdatedAt = utcNow;
    }

    private static readonly Dictionary<SiteSocialPlatform, string[]> Hosts = new()
    {
        [SiteSocialPlatform.Facebook] = ["facebook.com", "fb.com", "fb.me"],
        [SiteSocialPlatform.Instagram] = ["instagram.com"],
        [SiteSocialPlatform.TikTok] = ["tiktok.com"],
        [SiteSocialPlatform.YouTube] = ["youtube.com", "youtu.be"],
        [SiteSocialPlatform.X] = ["x.com", "twitter.com"],
    };

    /// <summary>
    /// Accepts only an absolute https address on the platform's own domain (or a sub-domain such as www.), without
    /// credentials, so an administrator typo or a pasted tracking redirect cannot send visitors elsewhere.
    /// </summary>
    public static bool TryNormalize(SiteSocialPlatform platform, string? url, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(url) || url.Length > UrlMaxLength) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort) return false;
        if (!Hosts.TryGetValue(platform, out var allowed)) return false;

        var host = uri.IdnHost.ToLowerInvariant();
        if (!allowed.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal))) return false;

        normalized = uri.AbsoluteUri;
        return normalized.Length <= UrlMaxLength;
    }
}
