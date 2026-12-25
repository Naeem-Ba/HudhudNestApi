namespace HudhudNestApi.Domain.Notifications.Enums;

public enum NotificationType
{
    NewMessage = 1,
    PropertyStatusChanged = 2,
    PropertyPriceChanged = 3,
    PropertyPublished = 4,
    PropertyUnpublished = 5,

    VisitRequested = 6,
    VisitConfirmed = 7,
    VisitDeclined = 8,
    VisitCancelled = 9,

    ReviewAdded = 10,
    PhoneVerification = 11,

    /// <summary>Phase-0, Task 3 — a newly published property matched one of the user's saved searches.</summary>
    SavedSearchMatch = 12,

    /// <summary>Another user submitted a UserRating (public profile trust score) about this user.</summary>
    UserRated = 13,

    /// <summary>
    /// The owner's listing is approaching the end of its publication window.
    /// Raised once per publication period by ListingExpiryHostedService — the
    /// Property.ExpiryWarningSentAt stamp is what keeps it from repeating every sweep.
    /// </summary>
    ListingExpiringSoon = 14,

    /// <summary>
    /// The owner's listing has expired: hidden from search, and on a grace clock
    /// (ListingLifecyclePolicy.GracePeriodBeforeDeletion) after which it is deleted.
    /// This is the notification the user acts on to pay for an extension.
    /// </summary>
    ListingExpired = 15,

    /// <summary>
    /// B-2 (RELEASE-BLOCKERS-AR.md): an agency owner sent the recipient an AgencyInvitation.
    /// Raised by CreateAgencyInvitationCommandHandler; RelatedEntityId is the invitation id.
    /// </summary>
    AgencyInvitationReceived = 16,

    /// <summary>The recipient's agency invitation was accepted. Sent to the agency owner.</summary>
    AgencyInvitationAccepted = 17,

    /// <summary>The recipient's agency invitation was declined. Sent to the agency owner.</summary>
    AgencyInvitationDeclined = 18,

    /// <summary>
    /// HudhudNest Services Marketplace: a new ServiceRequest was submitted. Sent to the
    /// ServiceProvider's UserId. Raised by CreateServiceRequestCommandHandler.
    /// </summary>
    ServiceRequestSubmitted = 19,

    /// <summary>The provider accepted a ServiceRequest. Sent to the requester.</summary>
    ServiceRequestAccepted = 20,

    /// <summary>The provider rejected a ServiceRequest. Sent to the requester.</summary>
    ServiceRequestRejected = 21,

    /// <summary>The provider scheduled a ServiceRequest. Sent to the requester.</summary>
    ServiceRequestScheduled = 22,

    /// <summary>The provider marked a ServiceRequest completed. Sent to the requester.</summary>
    ServiceRequestCompleted = 23,

    /// <summary>Either side cancelled a ServiceRequest. Sent to the other side.</summary>
    ServiceRequestCancelled = 24,

    /// <summary>A ServiceReview was added. Sent to the ServiceProvider's UserId.</summary>
    ServiceReviewAdded = 25,

    /// <summary>Short-stay: a guest submitted a new booking (Request or Instant). Sent to the
    /// listing owner. Raised by CreateBookingCommandHandler.</summary>
    ShortStayBookingRequested = 26,

    /// <summary>Short-stay: the host approved a Pending booking. Sent to the guest.</summary>
    ShortStayBookingApproved = 27,

    /// <summary>Short-stay: the host rejected a booking, or it lost out to another approved
    /// overlapping request. Sent to the guest.</summary>
    ShortStayBookingRejected = 28,

    /// <summary>Short-stay: a booking reached BookingStatus.Confirmed. Sent to the guest.</summary>
    ShortStayBookingConfirmed = 29,

    /// <summary>Short-stay: a booking was cancelled by the guest. Sent to the host.</summary>
    ShortStayBookingCancelled = 30,

    /// <summary>Short-stay: a new review was left for a listing. Sent to the host.</summary>
    ShortStayReviewAdded = 31,

    /// <summary>The owner proposed an alternate date/time for a Pending VisitRequest. Sent to the requester.</summary>
    VisitRescheduleProposed = 32,

    /// <summary>The requester accepted the owner's alternate date/time. Sent to the property owner.</summary>
    VisitRescheduleAccepted = 33,

    /// <summary>The requester declined the owner's alternate date/time. Sent to the property owner.</summary>
    VisitRescheduleDeclined = 34,

    /// <summary>
    /// Valuation Stage 5 (24h SLA): a ValuationInquiry passed its 24h ExpiresAt without
    /// reaching Completed. Sent to the requester (RequesterId) — never raised for an
    /// anonymous inquiry (RequesterId null), since there is no account to notify. Raised by
    /// ValuationInquiryExpiryHostedService via ValuationSlaEnforcementService.
    /// </summary>
    ValuationInquiryExpired = 35,

    /// <summary>
    /// Valuation Stage 5 (24h SLA): a ValuationOfficeInvitation was still Sent (unanswered)
    /// when its parent inquiry's SLA window closed. Sent to the invited agency's owner
    /// (Agency.OwnerUserId), same resolution AgencyInvitation notifications already use.
    /// Raised by ValuationInquiryExpiryHostedService via ValuationSlaEnforcementService.
    /// </summary>
    ValuationOfficeInvitationExpired = 36,

    /// <summary>
    /// Remediation H2 — a ValuationInquiry reached Completed because every invitation
    /// OfficeMatchingService sent for it has now been answered (no more Sent invitations
    /// remain), so the customer no longer has to wait out the full 24h SLA window to see a
    /// result. Sent to the requester (RequesterId) — never raised for an anonymous inquiry,
    /// same rule ValuationInquiryExpired already applies. Raised by
    /// SubmitOfficeResponseCommandHandler when the last outstanding response arrives, and
    /// retried by ValuationSlaEnforcementService (ResultReadyNotifiedAt) if that first attempt
    /// fails.
    /// </summary>
    ValuationResultReady = 37,

    /// <summary>
    /// Remediation M4 — a ValuationInquiry has been open for 18h without reaching a terminal
    /// state (Completed/Expired), warning the requester the 24h SLA window is closing soon.
    /// Sent at most once per inquiry (ValuationInquiry.ReminderSentAt is the idempotency
    /// stamp) — never raised for an anonymous inquiry, same rule as the other Valuation
    /// notifications. Raised by ValuationInquiryExpiryHostedService via
    /// ValuationSlaEnforcementService.
    /// </summary>
    ValuationInquiryReminderSoon = 38,

    /// <summary>
    /// A customer messaged an agency member about one of the agency's listings. Sent to the
    /// agency owner as an awareness notice only: the message itself still goes to the listing
    /// publisher, and its content is not copied here. RelatedEntityId is the message id.
    /// Raised by SendMessageCommandHandler.
    /// </summary>
    AgencyMemberInquiry = 39,

    // ── Service provider onboarding and management. RelatedEntityId is the
    // ServiceProviderApplication id for the application events and the ServiceProvider id
    // for the provider status events. Raised by the provider application/admin handlers.

    /// <summary>An admin asked the applicant for more information.</summary>
    ServiceProviderApplicationInfoRequested = 40,

    /// <summary>The application was approved and the provider profile is active.</summary>
    ServiceProviderApplicationApproved = 41,

    /// <summary>The application was rejected, with the reason.</summary>
    ServiceProviderApplicationRejected = 42,

    /// <summary>The provider was suspended, reactivated or had its approval revoked.</summary>
    ServiceProviderStatusChanged = 43,

    /// <summary>
    /// An administrator took the recipient's listing down. The message carries the reason; the listing is
    /// hidden and cannot be re-published or extended by its owner.
    /// </summary>
    ListingTakenDown = 44,

    /// <summary>An administrator lifted a take-down and the listing is public again.</summary>
    ListingRestored = 45,

    /// <summary>
    /// A visit the recipient had requested was cancelled because the listing was deleted or removed.
    /// Sent to the visitor; RelatedEntityId is the visit request id.
    /// </summary>
    VisitCancelledByHost = 46,

    /// <summary>The provider closed an accepted ServiceRequest as not delivered. Sent to the requester,
    /// who is asked why it did not happen from their side.</summary>
    ServiceRequestNotCompleted = 47,

    /// <summary>A customer opened a conversation about a service. Sent to the provider.</summary>
    ServiceInquiryReceived = 48,

    /// <summary>A new message in a service request thread. Sent to the other side.</summary>
    ServiceRequestMessage = 49,

    /// <summary>The customer has not confirmed an inquiry after two days. Sent to the customer.</summary>
    ServiceRequestConfirmReminder = 50,

    /// <summary>A month without contact: the request was closed by the system. Sent to both sides.</summary>
    ServiceRequestExpired = 51,

    // ── Listing reports (moderation). RelatedEntityId is the ListingReport id.

    /// <summary>A listing was reported. Sent to admins (never names the reporter).</summary>
    ListingReportSubmitted = 52,

    /// <summary>An admin asked the reporter for more information about their report.</summary>
    ListingReportInfoRequested = 53,

    /// <summary>The reporter's report was closed; the message says only whether action was taken.</summary>
    ListingReportClosed = 54,

    // ── Investment discovery. RelatedEntityId is the InvestmentProject id.

    /// <summary>Someone expressed interest in an investment project. Sent to admins (never names the person).</summary>
    InvestmentInterestReceived = 55,

    // ── Contact form. RelatedEntityId is the ContactMessage id.

    /// <summary>A visitor sent a message through the public contact form. Sent to admins.</summary>
    ContactMessageReceived = 56,

    // ── Plans and listing fees (manual settlement). RelatedEntityId is the plan request id or the fee Transaction id.

    /// <summary>An administrator approved the user's paid-plan request; the plan is active.</summary>
    PlanRequestApproved = 57,

    /// <summary>An administrator declined the user's paid-plan request (payment not received).</summary>
    PlanRequestRejected = 58,

    /// <summary>The user's listing fee (extension or featured placement) was confirmed and delivered.</summary>
    ListingFeeConfirmed = 59,

    /// <summary>The user's listing fee was declined (payment not received); the listing is untouched.</summary>
    ListingFeeRejected = 60,

    /// <summary>A time-limited plan ends in a few days.</summary>
    PlanExpiringSoon = 61,

    /// <summary>A time-limited plan ended; the account is back on the free tier's limits.</summary>
    PlanExpired = 62,

    /// <summary>
    /// The reporter answered an admin's question about their report. Sent to the assigned admin (or to all
    /// admins when nobody is assigned); the message carries an excerpt of the answer. RelatedEntityId is the report id.
    /// </summary>
    ListingReportReporterResponded = 63,

    /// <summary>Growth engine P1: the price of a listing the recipient saved changed.</summary>
    FavoritePriceChanged = 64,

    /// <summary>Growth engine P2: a listing fits the recipient's search request (found by the matcher).</summary>
    SearchRequestMatch = 65,

    /// <summary>Growth engine P2: an advertiser proposed a listing for the recipient's search request.</summary>
    SearchRequestProposal = 66,

    /// <summary>Growth engine P2: new search requests fit one of the recipient's listings.</summary>
    ListingDemandMatch = 67,

    /// <summary>Growth engine P3: daily summary of new listings for a saved search set to "daily".</summary>
    SavedSearchDigest = 68,

    /// <summary>Growth engine P5: someone the recipient invited did the qualifying activity.</summary>
    ReferralQualified = 69,

    /// <summary>QA Phase 25 (P25-D07): a project the recipient follows (watchlist) posted an update. RelatedEntityId is the project id.</summary>
    InvestmentProjectUpdated = 70,

    // ── Online payments (payment engine). RelatedEntityId is the payment order id (or the subscription id).

    /// <summary>The provider confirmed the payment and what was bought has been delivered.</summary>
    PaymentSucceeded = 71,

    /// <summary>The payment failed or was declined; nothing was charged and nothing was delivered.</summary>
    PaymentFailed = 72,

    /// <summary>The payment is still being processed by the provider; the customer is told it is not confirmed yet.</summary>
    PaymentPending = 73,

    /// <summary>A refund was completed.</summary>
    PaymentRefunded = 74,

    /// <summary>An automatic renewal succeeded.</summary>
    SubscriptionRenewed = 75,

    /// <summary>An automatic renewal failed; the plan stays active during the grace period.</summary>
    SubscriptionRenewalFailed = 76,

    /// <summary>The subscription was cancelled and ends at the end of the paid period.</summary>
    SubscriptionCancelled = 77,

    /// <summary>Paid, but what was bought could not be delivered; a refund was opened.</summary>
    PaymentDeliveryFailed = 78,

    /// <summary>The price rose above what the customer agreed to, so automatic renewal paused until they approve it.</summary>
    SubscriptionRenewalNeedsApproval = 79,

    /// <summary>A customer's valuation request was sent to the agency; RelatedEntityId is the invitation id.</summary>
    ValuationOfficeInvited = 80,

    /// <summary>A guest or host wrote about a short-stay booking; RelatedEntityId is the booking id.</summary>
    ShortStayBookingMessage = 81,

    // ── Investment offering (audit D-02). Sent to the offering office. RelatedEntityId is the InvestmentProject id.

    /// <summary>The administrator returned the office's project with a reason; it can be edited and sent again.</summary>
    InvestmentOfficeReturned = 82,

    /// <summary>The administrator approved the office's project.</summary>
    InvestmentOfficeApproved = 83,

    /// <summary>The office's project went live on the public investment pages.</summary>
    InvestmentOfficePublished = 84,

    // ── Founding Office badge. Sent to the office owner. RelatedEntityId is the Agency id.

    /// <summary>An administrator granted the office the Founding Office badge.</summary>
    FoundingOfficeGranted = 85,

    /// <summary>An administrator withdrew the badge. The notice never carries the internal reason.</summary>
    FoundingOfficeRevoked = 86,

    // ── Public leads (buy/rent requests without an account). Sent to the office owner. RelatedEntityId is the
    // LeadAssignment id of that office; the text never carries the visitor's name or phone.

    /// <summary>A new buy or rent request was assigned to the office.</summary>
    LeadReceived = 87,

    /// <summary>
    /// A request found no eligible office. Sent to the administrators so it is not forgotten. RelatedEntityId is the
    /// PublicLead id; the text carries only the kind and the reference, never the visitor's data.
    /// </summary>
    LeadUnassigned = 88,

    /// <summary>
    /// Someone asked for a buy/rent request on a private owner's listing. Sent to that owner, at most once per listing per day.
    /// RelatedEntityId is the property; the text carries no data of the visitor and no number of requests.
    /// </summary>
    ListingInterest = 89,

    // ── Lead lifecycle (2026-12-09). RelatedEntityId is always the PublicLead id; no text carries visitor data. ──

    /// <summary>Administrators: nobody viewed the request within the escalation window; offices were added or none was available.</summary>
    LeadEscalated = 90,

    /// <summary>Administrators: no office reported contact within the unhandled threshold (working days).</summary>
    LeadUnhandled = 91,

    /// <summary>Administrators: the response target passed with no contact reported. The request is never closed because of it.</summary>
    LeadResponseOverdue = 92,

    /// <summary>The signed-in customer: we are still following the request. Wording never promises an answer.</summary>
    LeadStillFollowing = 93,

    /// <summary>The signed-in customer: an office reported the request as completed; please confirm. RelatedEntityId is the PublicLead id.</summary>
    LeadConfirmCompletion = 94,

    /// <summary>The signed-in customer: the request was closed on the office's word after the grace period, without their confirmation.</summary>
    LeadClosedUnconfirmed = 95,

    /// <summary>An office: another office may have completed the request. RelatedEntityId is that office's own LeadAssignment id. Names no office.</summary>
    LeadMaybeCompletedElsewhere = 96,

    /// <summary>An office: the request was closed. RelatedEntityId is that office's own LeadAssignment id. Names no office and gives no reason.</summary>
    LeadClosedForOffice = 97,

    /// <summary>Administrators: the customer said the contact was not suitable (details are in the request's history). RelatedEntityId is the PublicLead id.</summary>
    LeadCustomerFeedback = 98,

    /// <summary>The provider started a ServiceRequest (InProgress). Sent to the requester; RelatedEntityId is the ServiceRequest id.</summary>
    ServiceRequestStarted = 99,

    /// <summary>Administration approved, rejected, suspended or reactivated the office. Sent to its owner; RelatedEntityId is the Agency id.</summary>
    AgencyAdministrationDecision = 100,
}
