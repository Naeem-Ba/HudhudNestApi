namespace HudhudNestApi.Domain.Agencies.Enums;

/// <summary>What happened on an office's public profile. Stored as text.</summary>
public enum AgencyProfileEventType
{
    /// <summary>The office page was opened.</summary>
    ProfileView = 1,

    /// <summary>The printed QR code was scanned (recorded by the server when /o/{code} is resolved).</summary>
    QrScan = 2,

    /// <summary>A contact button was used (phone, WhatsApp, email).</summary>
    ContactClick = 3,

    /// <summary>One of the office's listings was opened from the office page.</summary>
    ListingClick = 4,

    /// <summary>The office page was shared.</summary>
    Share = 5
}

/// <summary>The contact or share channel of an event; <see cref="None"/> for events without one.</summary>
public enum AgencyEventChannel
{
    None = 0,
    Phone = 1,
    WhatsApp = 2,
    Email = 3,
    NativeShare = 4,
    CopyLink = 5
}

/// <summary>Where a profile view came from; <see cref="None"/> for other events. A closed list, never free text.</summary>
public enum AgencyEventSource
{
    None = 0,
    Direct = 1,
    Qr = 2,
    Directory = 3,
    Listing = 4,
    Share = 5
}
