using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Domain.ShortStay.Entities;

/// <summary>
/// A short-stay listing a user saved. The counterpart of <c>Favorite</c> for sale/rent listings: the
/// same endpoints and the same list serve both, but short stays have ids of their own, so a row here
/// can never be mistaken for (or collide with) a saved property. Composite key (UserId, ShortStayListingId).
/// </summary>
public class ShortStayFavorite
{
    public Guid UserId { get; set; }
    public Guid ShortStayListingId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public UserAccount User { get; set; } = null!;
    public ShortStayListing ShortStayListing { get; set; } = null!;
}
