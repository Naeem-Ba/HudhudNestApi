using HudhudNestApi.Domain.Notifications.Enums;

namespace HudhudNestApi.Application.Notifications;

/// <summary>What the client needs to open the screen an event belongs to. Never a substitute for authorization:
/// the target page re-checks access with the signed-in account.</summary>
public sealed record NotificationTarget(string Kind, Guid? Id, Guid? PropertyId);

/// <summary>Static facts about one notification type.</summary>
public sealed record NotificationKind(
    string Category,
    NotificationPriority Priority,
    string TargetKind,
    bool IsMandatory);

/// <summary>
/// The single place that says, for every <see cref="NotificationType"/>: its category (used for filters
/// and user preferences), its priority, which screen it opens, and whether the user may turn it off.
/// A test fails when a type has no row, so a new type cannot ship without a decision on each of these.
/// </summary>
public static class NotificationKindCatalog
{
    public const string Messages = "messages";
    public const string Listings = "listings";
    public const string SavedSearch = "saved-search";
    public const string Visits = "visits";
    public const string ShortStay = "short-stay";
    public const string Services = "services";
    public const string Agency = "agency";
    public const string Valuation = "valuation";
    public const string Account = "account";
    public const string Social = "social";

    private static readonly NotificationKind Fallback = new(Account, NotificationPriority.Normal, "notifications", false);

    private static readonly Dictionary<NotificationType, NotificationKind> Kinds = new()
    {
        [NotificationType.NewMessage] = new(Messages, NotificationPriority.Normal, "messages", false),
        [NotificationType.AgencyMemberInquiry] = new(Messages, NotificationPriority.Low, "property", false),

        [NotificationType.PropertyStatusChanged] = new(Listings, NotificationPriority.Normal, "property", false),
        [NotificationType.PropertyPriceChanged] = new(Listings, NotificationPriority.Low, "property", false),
        [NotificationType.PropertyPublished] = new(Listings, NotificationPriority.Normal, "property", false),
        [NotificationType.PropertyUnpublished] = new(Listings, NotificationPriority.Normal, "property", false),
        [NotificationType.ListingExpiringSoon] = new(Listings, NotificationPriority.High, "my-listings", true),
        [NotificationType.ListingExpired] = new(Listings, NotificationPriority.High, "my-listings", true),
        [NotificationType.ListingTakenDown] = new(Listings, NotificationPriority.High, "my-listings", true),
        [NotificationType.ListingRestored] = new(Listings, NotificationPriority.Normal, "my-listings", true),
        [NotificationType.ReviewAdded] = new(Listings, NotificationPriority.Low, "property", false),

        [NotificationType.SavedSearchMatch] = new(SavedSearch, NotificationPriority.Normal, "property", false),
        // Growth engine P1: an alert about a listing the user follows, so it shares the alerts switch.
        [NotificationType.FavoritePriceChanged] = new(SavedSearch, NotificationPriority.Normal, "property", false),
        // Growth engine P2: buyer side shares the alerts switch; the advertiser side is a listings notice.
        [NotificationType.SearchRequestMatch] = new(SavedSearch, NotificationPriority.Normal, "property", false),
        [NotificationType.SearchRequestProposal] = new(SavedSearch, NotificationPriority.Normal, "property", false),
        [NotificationType.ListingDemandMatch] = new(Listings, NotificationPriority.Low, "listing-demand", false),
        [NotificationType.SavedSearchDigest] = new(SavedSearch, NotificationPriority.Normal, "saved-searches", false),
        // Account holds only mandatory kinds; this one is rare (capped per month) and about the user's own invitations.
        [NotificationType.ReferralQualified] = new(Account, NotificationPriority.Normal, "referrals", true),
        // QA Phase 25 (P25-D07): an alert about something the user follows, so it shares the alerts switch (and can be muted).
        [NotificationType.InvestmentProjectUpdated] = new(SavedSearch, NotificationPriority.Normal, "investment", false),

        [NotificationType.VisitRequested] = new(Visits, NotificationPriority.Normal, "visit", false),
        [NotificationType.VisitConfirmed] = new(Visits, NotificationPriority.Normal, "visit", false),
        [NotificationType.VisitDeclined] = new(Visits, NotificationPriority.Normal, "visit", false),
        [NotificationType.VisitCancelled] = new(Visits, NotificationPriority.Normal, "visit", false),
        [NotificationType.VisitRescheduleProposed] = new(Visits, NotificationPriority.Normal, "visit", false),
        [NotificationType.VisitRescheduleAccepted] = new(Visits, NotificationPriority.Normal, "visit", false),
        [NotificationType.VisitRescheduleDeclined] = new(Visits, NotificationPriority.Normal, "visit", false),
        [NotificationType.VisitCancelledByHost] = new(Visits, NotificationPriority.Normal, "visit", false),

        [NotificationType.ShortStayBookingRequested] = new(ShortStay, NotificationPriority.Normal, "short-stay-booking", false),
        [NotificationType.ShortStayBookingApproved] = new(ShortStay, NotificationPriority.High, "short-stay-booking", true),
        [NotificationType.ShortStayBookingRejected] = new(ShortStay, NotificationPriority.High, "short-stay-booking", true),
        [NotificationType.ShortStayBookingConfirmed] = new(ShortStay, NotificationPriority.High, "short-stay-booking", true),
        [NotificationType.ShortStayBookingCancelled] = new(ShortStay, NotificationPriority.Normal, "short-stay-booking", false),
        [NotificationType.ShortStayReviewAdded] = new(ShortStay, NotificationPriority.Low, "short-stay-booking", false),
        [NotificationType.ShortStayBookingMessage] = new(ShortStay, NotificationPriority.Normal, "short-stay-booking", false),

        [NotificationType.ServiceRequestSubmitted] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceRequestAccepted] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceRequestRejected] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceRequestScheduled] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceRequestStarted] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceRequestCompleted] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceRequestCancelled] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceReviewAdded] = new(Services, NotificationPriority.Low, "service-request", false),
        [NotificationType.ServiceRequestNotCompleted] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceInquiryReceived] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceRequestMessage] = new(Services, NotificationPriority.Normal, "service-request", false),
        [NotificationType.ServiceRequestConfirmReminder] = new(Services, NotificationPriority.Low, "service-request", false),
        [NotificationType.ServiceRequestExpired] = new(Services, NotificationPriority.Low, "service-request", false),
        [NotificationType.ServiceProviderApplicationInfoRequested] = new(Services, NotificationPriority.High, "provider-application", true),
        [NotificationType.ServiceProviderApplicationApproved] = new(Services, NotificationPriority.High, "provider-application", true),
        [NotificationType.ServiceProviderApplicationRejected] = new(Services, NotificationPriority.High, "provider-application", true),
        [NotificationType.ServiceProviderStatusChanged] = new(Services, NotificationPriority.High, "provider-application", true),

        [NotificationType.AgencyInvitationReceived] = new(Agency, NotificationPriority.Normal, "agency-invitation", false),
        [NotificationType.AgencyInvitationAccepted] = new(Agency, NotificationPriority.Normal, "agency", false),
        [NotificationType.AgencyInvitationDeclined] = new(Agency, NotificationPriority.Normal, "agency", false),

        [NotificationType.ValuationInquiryExpired] = new(Valuation, NotificationPriority.Normal, "valuation", false),
        // Office side: opens the agency's valuation inbox, not the customer's request page.
        [NotificationType.ValuationOfficeInvited] = new(Valuation, NotificationPriority.High, "valuation-office", false),
        [NotificationType.ValuationOfficeInvitationExpired] = new(Valuation, NotificationPriority.Normal, "valuation-office", false),
        [NotificationType.ValuationResultReady] = new(Valuation, NotificationPriority.Normal, "valuation", false),
        [NotificationType.ValuationInquiryReminderSoon] = new(Valuation, NotificationPriority.Normal, "valuation", false),

        [NotificationType.PhoneVerification] = new(Account, NotificationPriority.High, "phone-verify", true),
        // Listing reports: no new preference category; mandatory so "account" stays un-mutable (a reporter must see an info request).
        [NotificationType.ListingReportSubmitted] = new(Account, NotificationPriority.Normal, "admin-listing-report", true),
        [NotificationType.ListingReportReporterResponded] = new(Account, NotificationPriority.Normal, "admin-listing-report", true),
        [NotificationType.ListingReportInfoRequested] = new(Account, NotificationPriority.High, "my-listing-report", true),
        [NotificationType.ListingReportClosed] = new(Account, NotificationPriority.Normal, "my-listing-report", true),
        // Admin-only; mandatory like the listing-report notice so the account category stays un-mutable.
        [NotificationType.InvestmentInterestReceived] = new(Account, NotificationPriority.Normal, "admin-investment", true),
        // The office hears what the administrator decided about its project: operational, so not switchable.
        [NotificationType.InvestmentOfficeReturned] = new(Agency, NotificationPriority.High, "agency-investment", true),
        [NotificationType.InvestmentOfficeApproved] = new(Agency, NotificationPriority.Normal, "agency-investment", true),
        [NotificationType.InvestmentOfficePublished] = new(Agency, NotificationPriority.Normal, "agency-investment", true),
        [NotificationType.AgencyAdministrationDecision] = new(Agency, NotificationPriority.High, "agency", true),
        [NotificationType.FoundingOfficeGranted] = new(Agency, NotificationPriority.Normal, "agency", true),
        [NotificationType.FoundingOfficeRevoked] = new(Agency, NotificationPriority.High, "agency", true),
        // A new request for the office: operational, so not switchable. Opens the office's lead page.
        [NotificationType.LeadReceived] = new(Agency, NotificationPriority.High, "office-lead", true),
        // A private owner's listing drew a request: generic, switchable, opens the listing.
        [NotificationType.ListingInterest] = new(Listings, NotificationPriority.Normal, "property", false),
        // Lead lifecycle: three admin-only notices that open the admin lead page, and one customer notice for the request page.
        [NotificationType.LeadEscalated] = new(Account, NotificationPriority.High, "admin-lead", true),
        [NotificationType.LeadUnhandled] = new(Account, NotificationPriority.High, "admin-lead", true),
        [NotificationType.LeadResponseOverdue] = new(Account, NotificationPriority.High, "admin-lead", true),
        [NotificationType.LeadStillFollowing] = new(Account, NotificationPriority.Normal, "my-requests", true),
        // Lead closure and completion: the customer's two notices, two office notices (which open the office's own assignment), one admin notice.
        [NotificationType.LeadConfirmCompletion] = new(Account, NotificationPriority.High, "my-requests", true),
        [NotificationType.LeadClosedUnconfirmed] = new(Account, NotificationPriority.Normal, "my-requests", true),
        [NotificationType.LeadMaybeCompletedElsewhere] = new(Agency, NotificationPriority.Normal, "office-lead", true),
        [NotificationType.LeadClosedForOffice] = new(Agency, NotificationPriority.Low, "office-lead", true),
        [NotificationType.LeadCustomerFeedback] = new(Account, NotificationPriority.High, "admin-lead", true),
        // Admin-only: a request that found no office. Opens the admin lead page.
        [NotificationType.LeadUnassigned] = new(Account, NotificationPriority.High, "admin-lead", true),
        // Admin-only, like the two notices above.
        [NotificationType.ContactMessageReceived] = new(Account, NotificationPriority.Normal, "admin-contact", true),
        // Money and plan events are never switchable: the user paid by hand and must hear what became of it.
        [NotificationType.PlanRequestApproved] = new(Account, NotificationPriority.High, "pricing", true),
        [NotificationType.PlanRequestRejected] = new(Account, NotificationPriority.High, "pricing", true),
        [NotificationType.PlanExpiringSoon] = new(Account, NotificationPriority.High, "pricing", true),
        [NotificationType.PlanExpired] = new(Account, NotificationPriority.High, "pricing", true),
        [NotificationType.ListingFeeConfirmed] = new(Listings, NotificationPriority.High, "my-listings", true),
        [NotificationType.ListingFeeRejected] = new(Listings, NotificationPriority.High, "my-listings", true),
        // Online payments: money events are never switchable.
        [NotificationType.PaymentSucceeded] = new(Account, NotificationPriority.High, "billing", true),
        [NotificationType.PaymentFailed] = new(Account, NotificationPriority.High, "billing", true),
        [NotificationType.PaymentPending] = new(Account, NotificationPriority.Normal, "billing", true),
        [NotificationType.PaymentRefunded] = new(Account, NotificationPriority.High, "billing", true),
        [NotificationType.SubscriptionRenewed] = new(Account, NotificationPriority.Normal, "billing", true),
        [NotificationType.SubscriptionRenewalFailed] = new(Account, NotificationPriority.High, "billing", true),
        [NotificationType.SubscriptionCancelled] = new(Account, NotificationPriority.Normal, "billing", true),
        [NotificationType.PaymentDeliveryFailed] = new(Account, NotificationPriority.High, "billing", true),
        [NotificationType.SubscriptionRenewalNeedsApproval] = new(Account, NotificationPriority.High, "billing", true),
        [NotificationType.UserRated] = new(Social, NotificationPriority.Low, "profile", false),
    };

    /// <summary>True when the type has an explicit row (the catalog test requires this for every type).</summary>
    public static bool IsDefined(NotificationType type) => Kinds.ContainsKey(type);

    public static NotificationKind Describe(NotificationType type) =>
        Kinds.TryGetValue(type, out var kind) ? kind : Fallback;

    public static NotificationTarget TargetFor(NotificationType type, Guid? propertyId, Guid? relatedEntityId)
    {
        var kind = Describe(type);
        return kind.TargetKind switch
        {
            // The related id of a message notification is the message id: the thread is the property's.
            "messages" => new NotificationTarget(kind.TargetKind, null, propertyId),
            "property" or "my-listings" or "listing-demand" => new NotificationTarget(kind.TargetKind, null, propertyId),
            "phone-verify" or "notifications" => new NotificationTarget(kind.TargetKind, null, null),
            "profile" => new NotificationTarget(kind.TargetKind, relatedEntityId, null),
            _ => new NotificationTarget(kind.TargetKind, relatedEntityId, propertyId),
        };
    }
}
