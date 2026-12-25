namespace HudhudNestApi.Application.Notifications.Localization;

/// <summary>Catalog keys for the sentences handlers pass to <see cref="Interfaces.INotificationService"/>.</summary>
public static class NotificationKeys
{
    // Visit details (the part after the property title).
    public const string VisitRequestedDetail = "visit.detail.requested";
    public const string VisitConfirmedDetail = "visit.detail.confirmed";
    public const string VisitDeclinedDetail = "visit.detail.declined";
    public const string VisitCancelledDetail = "visit.detail.cancelled";
    public const string VisitCancelledListingRemovedDetail = "visit.detail.cancelled_listing_removed";
    public const string VisitProposedDetail = "visit.detail.proposed";
    public const string VisitRescheduleAcceptedDetail = "visit.detail.reschedule_accepted";
    public const string VisitRescheduleDeclinedDetail = "visit.detail.reschedule_declined";
    public const string NoteFromOwner = "note.owner";
    public const string NoteDeclineReason = "note.decline_reason";
    public const string NoteFromVisitor = "note.visitor";

    // Property/listing details.
    public const string StatusChangedDetail = "detail.status_change";
    public const string ColdRentChangedDetail = "detail.cold_rent";
    public const string WarmRentChangedDetail = "detail.warm_rent";
    public const string PurchasePriceChangedDetail = "detail.purchase_price";
    public const string ReviewAddedDetail = "detail.review_added";

    // Service marketplace details.
    public const string ServiceSubmittedDetail = "service.detail.submitted";
    public const string ServiceAcceptedDetail = "service.detail.accepted";
    public const string ServiceRejectedDetail = "service.detail.rejected";
    public const string ServiceScheduledDetail = "service.detail.scheduled";
    public const string ServiceStartedDetail = "service.detail.started";
    public const string ServiceCompletedDetail = "service.detail.completed";
    public const string ServiceCancelledDetail = "service.detail.cancelled";
    public const string ServiceReviewAddedDetail = "service.detail.review_added";
    public const string ServiceNotCompletedDetail = "service.detail.not_completed";
    public const string ServiceInquiryDetail = "service.detail.inquiry";
    public const string ServiceMessageDetail = "service.detail.message";
    public const string ServiceConfirmReminderDetail = "service.detail.confirm_reminder";
    public const string ServiceExpiredDetail = "service.detail.expired";

    // Service provider onboarding and management.
    public const string ProviderApplicationInfoRequested = "msg.provider_application_info_requested";
    public const string ProviderApplicationApproved = "msg.provider_application_approved";
    public const string ProviderApplicationRejected = "msg.provider_application_rejected";
    public const string ProviderSuspended = "msg.provider_suspended";
    public const string ProviderReactivated = "msg.provider_reactivated";
    public const string ProviderRevoked = "msg.provider_revoked";

    // Investment discovery.
    public const string InvestmentInterestReceived = "msg.investment_interest_received";
    public const string InvestmentProjectUpdated = "msg.investment_project_updated";
    public const string InvestmentOfficeReturned = "msg.investment_office_returned";
    public const string InvestmentOfficeApproved = "msg.investment_office_approved";
    public const string InvestmentOfficePublished = "msg.investment_office_published";
    public const string AgencyApproved = "msg.agency_approved";
    public const string AgencyRejected = "msg.agency_rejected";
    public const string AgencySuspended = "msg.agency_suspended";
    public const string AgencyReactivated = "msg.agency_reactivated";
    public const string FoundingOfficeGranted = "msg.founding_office_granted";
    public const string FoundingOfficeRevoked = "msg.founding_office_revoked";
    public const string LeadReceived = "msg.lead_received";
    public const string LeadUnassigned = "msg.lead_unassigned";
    public const string ListingInterest = "msg.listing_interest";
    public const string LeadEscalatedAdded = "msg.lead_escalated_added";
    public const string LeadEscalatedNone = "msg.lead_escalated_none";
    public const string LeadEscalatedLimit = "msg.lead_escalated_limit";
    public const string LeadUnhandled = "msg.lead_unhandled";
    public const string LeadResponseOverdue = "msg.lead_response_overdue";
    public const string LeadStillFollowing = "msg.lead_still_following";
    public const string LeadConfirmCompletion = "msg.lead_confirm_completion";
    public const string LeadClosedUnconfirmed = "msg.lead_closed_unconfirmed";
    public const string LeadMaybeCompletedElsewhere = "msg.lead_maybe_completed_elsewhere";
    public const string LeadClosedForOffice = "msg.lead_closed_for_office";
    public const string LeadCustomerFeedback = "msg.lead_customer_feedback";
    public const string LeadKindBuy = "msg.lead_kind_buy";
    public const string LeadKindRent = "msg.lead_kind_rent";

    // Contact form.
    public const string ContactMessageReceived = "msg.contact_message_received";
    public const string ContactMessageNoSubject = "msg.contact_message_no_subject";

    // Plans and listing fees (manual settlement).
    public const string PlanRequestApproved = "msg.plan_request_approved";
    public const string PlanRequestRejected = "msg.plan_request_rejected";
    public const string PlanRequestRejectedWithReason = "msg.plan_request_rejected_reason";
    public const string ListingFeeConfirmedExtension = "msg.listing_fee_confirmed_extension";
    public const string ListingFeeConfirmedFeatured = "msg.listing_fee_confirmed_featured";
    public const string ListingFeeRejected = "msg.listing_fee_rejected";
    public const string ListingFeeRejectedWithReason = "msg.listing_fee_rejected_reason";
    public const string ExtraListingApproved = "msg.extra_listing_approved";
    public const string ExtraListingRejected = "msg.extra_listing_rejected";
    public const string ExtraListingRejectedWithReason = "msg.extra_listing_rejected_reason";
    public const string PlanExpiringSoon = "msg.plan_expiring_soon";
    public const string PlanExpired = "msg.plan_expired";
    // Online payments.
    public const string PaymentSucceeded = "msg.payment_succeeded";
    public const string PaymentFailed = "msg.payment_failed";
    public const string PaymentPending = "msg.payment_pending";
    public const string PaymentRefunded = "msg.payment_refunded";
    public const string SubscriptionRenewed = "msg.subscription_renewed";
    public const string SubscriptionRenewalFailed = "msg.subscription_renewal_failed";
    public const string SubscriptionCancelled = "msg.subscription_cancelled";
    public const string PaymentDeliveryFailed = "msg.payment_delivery_failed";
    public const string SubscriptionRenewalNeedsApproval = "msg.subscription_renewal_needs_approval";
    public const string FeeKindExtension = "generic.fee_extension";
    public const string FeeKindFeatured = "generic.fee_featured";

    /// <summary>Localized name of a plan tier (free, basic, premium, elite); an unknown tier is passed through.</summary>
    public static NotificationText PlanName(string tier) => tier.ToLowerInvariant() switch
    {
        "free" => NotificationText.Of("generic.plan_free"),
        "basic" => NotificationText.Of("generic.plan_basic"),
        "premium" => NotificationText.Of("generic.plan_premium"),
        "elite" => NotificationText.Of("generic.plan_elite"),
        _ => NotificationText.FromLiteral(tier)
    };

    // Listing reports (moderation).
    public const string ListingReportSubmitted = "msg.listing_report_submitted";
    public const string ListingReportSubmittedUrgent = "msg.listing_report_submitted_urgent";
    public const string ListingReportInfoRequested = "msg.listing_report_info_requested";
    public const string ListingReportSubmittedWithDetails = "msg.listing_report_submitted_details";
    public const string ListingReportSubmittedUrgentWithDetails = "msg.listing_report_submitted_urgent_details";
    public const string ListingReportReporterResponded = "msg.listing_report_reporter_responded";
    public const string ListingReportClosedActionTaken = "msg.listing_report_closed_action";
    public const string ListingReportClosedNoViolation = "msg.listing_report_closed_no_violation";

    /// <summary>The reason's name in the recipient's language, e.g. "report.reason.Fraud".</summary>
    public static string ListingReportReason(Domain.Moderation.Enums.ListingReportReason reason) => $"report.reason.{reason}";

    // Short-stay details.
    public const string ShortStayRequestedDetail = "shortstay.detail.requested";
    public const string ShortStayApprovedDetail = "shortstay.detail.approved";
    public const string ShortStayOtherBookingTakenDetail = "shortstay.detail.other_booking_taken";
    public const string ShortStayConfirmedDetail = "shortstay.detail.confirmed";
    public const string ShortStayRejectedDetail = "shortstay.detail.rejected";
    public const string ShortStayCancelledByGuestDetail = "shortstay.detail.cancelled_by_guest";
    public const string ShortStayReviewAddedDetail = "shortstay.detail.review_added";
    public const string ShortStayBookingMessageDetail = "shortstay.detail.booking_message";
    public const string ShortStayExpiredGuestDetail = "shortstay.detail.expired_guest";
    public const string ShortStayExpiredHostDetail = "shortstay.detail.expired_host";
    public const string ShortStayListingRestoredDetail = "shortstay.detail.listing_restored";
}
