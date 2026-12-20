

namespace HudhudNestApi.Infrastructure.Identity.Entities;

/// <summary>
/// JWT refresh token with full security audit trail.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>SHA-256 hash of the token value (never the plain token — see RefreshTokenRepository.HashToken).</summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public bool IsRevoked { get; set; } = false;
    public DateTime? RevokedAt { get; set; }

    /// <summary>Token that replaced this one (rotation chain).</summary>
    public string? ReplacedByTokenHash { get; set; }

    /// <summary>IP address that created this token.</summary>
    public string? CreatedByIp { get; set; }

    /// <summary>IP address that revoked this token (helps detect theft).</summary>
    public string? RevokedByIp { get; set; }

    /// <summary>
    /// The sign-in this token belongs to. A login starts a family (FamilyId = its own Id); every rotation and every
    /// replay inside the grace window stays in the same family, so ending the session ends every member at once.
    /// Null only for tokens issued before the column existed: they get a family at their first rotation.
    /// </summary>
    public Guid? FamilyId { get; set; }

    // FK
    public Guid UserId { get; set; }
    public ApplicationUser User { get; set; } = null!;

    // Helper
    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
    public bool IsActive => !IsRevoked && !IsExpired;
}
