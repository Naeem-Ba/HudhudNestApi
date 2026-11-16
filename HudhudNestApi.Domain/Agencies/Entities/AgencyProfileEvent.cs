using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Agencies.Entities;

/// <summary>
/// One counted event on an office's public profile: the dedupe ledger behind the office statistics,
/// on the pattern of ListingViewEvent. The unique key (agency, type, channel, viewer, bucket) makes the
/// count idempotent under retries and concurrent requests: the same visitor is counted at most once per
/// event kind per cooldown window.
///
/// Privacy: no user id, IP address, user agent or location. <see cref="ViewerKeyHash"/> is a keyed HMAC of
/// the signed-in user id or of an opaque random visitor token. Rows are purged after the retention window
/// (90 days by default); the per-day totals in <see cref="AgencyProfileDailyStat"/> stay.
/// </summary>
public sealed class AgencyProfileEvent
{
    public const int ViewerKeyHashLength = 64;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid AgencyId { get; private set; }
    public AgencyProfileEventType Type { get; private set; }
    public AgencyEventChannel Channel { get; private set; }
    public AgencyEventSource Source { get; private set; }
    public string ViewerKeyHash { get; private set; } = string.Empty;
    public long Bucket { get; private set; }
    public DateTime OccurredAt { get; private set; }

    private AgencyProfileEvent() { }

    /// <summary>
    /// The combinations that make sense: a channel only on contact and share events, a source only on
    /// profile views and QR scans. Anything else is refused rather than stored as noise.
    /// </summary>
    public static bool IsValidCombination(AgencyProfileEventType type, AgencyEventChannel channel, AgencyEventSource source)
    {
        if (!Enum.IsDefined(type) || !Enum.IsDefined(channel) || !Enum.IsDefined(source))
            return false;

        return type switch
        {
            AgencyProfileEventType.ProfileView => channel == AgencyEventChannel.None && source != AgencyEventSource.None,
            AgencyProfileEventType.QrScan => channel == AgencyEventChannel.None && source == AgencyEventSource.Qr,
            AgencyProfileEventType.ContactClick => IsContactChannel(channel) && source == AgencyEventSource.None,
            AgencyProfileEventType.ListingClick => channel == AgencyEventChannel.None && source == AgencyEventSource.None,
            AgencyProfileEventType.Share => channel is AgencyEventChannel.NativeShare or AgencyEventChannel.CopyLink
                                            && source == AgencyEventSource.None,
            _ => false
        };
    }

    /// <summary>Channels a contact click can have: the direct ones, the website and the social networks.</summary>
    public static bool IsContactChannel(AgencyEventChannel channel)
        => channel is AgencyEventChannel.Phone or AgencyEventChannel.WhatsApp or AgencyEventChannel.Email
            or (>= AgencyEventChannel.Website and <= AgencyEventChannel.TikTok);

    public static AgencyProfileEvent Create(
        Guid agencyId, AgencyProfileEventType type, AgencyEventChannel channel, AgencyEventSource source,
        string viewerKeyHash, long bucket, DateTime occurredAtUtc)
    {
        if (agencyId == Guid.Empty)
            throw new DomainException("AgencyId is required.");
        if (!IsValidCombination(type, channel, source))
            throw new DomainException("Unknown office event.");
        if (string.IsNullOrEmpty(viewerKeyHash) || viewerKeyHash.Length != ViewerKeyHashLength)
            throw new DomainException("ViewerKeyHash must be a 64-character hex digest.");

        return new AgencyProfileEvent
        {
            AgencyId = agencyId,
            Type = type,
            Channel = channel,
            Source = source,
            ViewerKeyHash = viewerKeyHash,
            Bucket = bucket,
            OccurredAt = occurredAtUtc
        };
    }
}
