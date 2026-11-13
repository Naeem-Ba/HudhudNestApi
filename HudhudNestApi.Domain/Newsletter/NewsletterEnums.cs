namespace HudhudNestApi.Domain.Newsletter;

/// <summary>Lifecycle of one marketing e-mail subscription.</summary>
public enum NewsletterSubscriptionStatus
{
    /// <summary>Asked for, not confirmed yet. Receives nothing except the one confirmation e-mail.</summary>
    Pending = 1,

    /// <summary>Confirmed through the e-mail link (double opt-in). The only state that may receive marketing.</summary>
    Active = 2,

    /// <summary>Withdrawn. Acts as the suppression entry: nothing marketing may be sent to this address.</summary>
    Unsubscribed = 3
}

/// <summary>Append-only evidence trail of one subscription.</summary>
public enum NewsletterConsentEventType
{
    Requested = 1,
    Confirmed = 2,
    Withdrawn = 3,
    EmailErased = 4
}
