namespace HudhudNestApi.Domain.Audit.Constants;

public static class AuditActions
{
    public const string Login = "Login";
    public const string ChangePassword = "ChangePassword";
    public const string RoleChanged = "RoleChanged";
    public const string AdminRoleRequested = "AdminRoleRequestedByAdmin";
    public const string AdminMfaEnabled = "AdminMfaEnabled";
    public const string AdminMfaVerified = "AdminMfaVerified";
    public const string AdminMfaFailed = "AdminMfaFailed";
    public const string UserDisabled = "UserDisabled";
    public const string UserEnabled = "UserEnabled";
    public const string DeleteProperty = "DeleteProperty";
    public const string DeleteShortStayListing = "DeleteShortStayListing";
    public const string RefreshTokenReuseDetected = "RefreshTokenReuseDetected";
    public const string PhoneRegistrationOtpRequested = "PhoneRegistrationOtpRequested";
    public const string PhoneRegistrationCompleted = "PhoneRegistrationCompleted";
    public const string PhoneLoginSucceeded = "PhoneLoginSucceeded";
    public const string PhoneLoginFailed = "PhoneLoginFailed";
    public const string PhonePasswordResetOtpRequested = "PhonePasswordResetOtpRequested";
    public const string PhonePasswordResetCompleted = "PhonePasswordResetCompleted";
    public const string PhoneReverificationRequested = "PhoneReverificationRequested";
    public const string PhoneOwnershipReverified = "PhoneOwnershipReverified";
    public const string PhoneVerificationDueSoon = "PhoneVerificationDueSoon";
    public const string PhoneVerificationGraceStarted = "PhoneVerificationGraceStarted";
    public const string PhoneVerificationRestricted = "PhoneVerificationRestricted";
    public const string PhoneNumberChangeRequested = "PhoneNumberChangeRequested";
    public const string PhoneNumberChanged = "PhoneNumberChanged";
    public const string PhoneUnconfirmedClaimReleased = "PhoneUnconfirmedClaimReleased";
    public const string AccountDeletionCompleted = "AccountDeletionCompleted";
    public const string AccountDeletionRequested = "AccountDeletionRequested";
    public const string AccountDeletionCancelled = "AccountDeletionCancelled";
    public const string DataExportRequested = "DataExportRequested";

    // -- Admin dashboard: subscription lifecycle --------------------------
    public const string PlanActivatedByAdmin = "PlanActivatedByAdmin";
    public const string PlanExtendedByAdmin = "PlanExtendedByAdmin";
    public const string PlanCancelledByAdmin = "PlanCancelledByAdmin";
    public const string PlanRequestApprovedByAdmin = "PlanRequestApprovedByAdmin";
    public const string PlanRequestRejectedByAdmin = "PlanRequestRejectedByAdmin";
    public const string FeaturedRequestRejectedByAdmin = "FeaturedRequestRejectedByAdmin";
    public const string ExtensionRequestRejectedByAdmin = "ExtensionRequestRejectedByAdmin";
    public const string ExtraListingRequestApprovedByAdmin = "ExtraListingRequestApprovedByAdmin";
    public const string ExtraListingRequestRejectedByAdmin = "ExtraListingRequestRejectedByAdmin";

    // -- Admin dashboard: listing lifecycle --------------------------------
    public const string ListingFeaturedByAdmin = "ListingFeaturedByAdmin";
    public const string ListingUnfeaturedByAdmin = "ListingUnfeaturedByAdmin";
    public const string ListingExtendedByAdmin = "ListingExtendedByAdmin";
    /// <summary>Points at a row in AdministrativeDecisions, which is the record; this one only adds the network address.</summary>
    public const string AdministrativeDecisionRecorded = "AdministrativeDecisionRecorded";
    public const string ListingTakenDownByAdmin = "ListingTakenDownByAdmin";
    public const string ListingRestoredByAdmin = "ListingRestoredByAdmin";

    // An office owner changed the status of a listing published by one of the office's agents
    // (listing status control, 2026-11-18). The owner's own changes are not audited, as before.
    public const string ListingStatusChangedByAgencyOwner = "ListingStatusChangedByAgencyOwner";

    public const string ShortStayListingTakenDownByAdmin = "ShortStayListingTakenDownByAdmin";
    public const string ShortStayListingRestoredByAdmin = "ShortStayListingRestoredByAdmin";

    // -- Admin dashboard: valuation module (Stage 8) -----------------------
    public const string ValuationOfficeFlaggedForReviewByAdmin = "ValuationOfficeFlaggedForReviewByAdmin";
    public const string ValuationOfficeReviewFlagClearedByAdmin = "ValuationOfficeReviewFlagClearedByAdmin";

    // -- Admin dashboard: app update management ----------------------------
    public const string AppReleaseCreatedByAdmin = "AppReleaseCreatedByAdmin";
    public const string AppReleaseUpdatedByAdmin = "AppReleaseUpdatedByAdmin";
    public const string AppReleaseEnabledByAdmin = "AppReleaseEnabledByAdmin";
    public const string AppReleaseDisabledByAdmin = "AppReleaseDisabledByAdmin";
    public const string CurrencyRateUpdatedByAdmin = "CurrencyRateUpdatedByAdmin";
    public const string AppReleaseDeletedByAdmin = "AppReleaseDeletedByAdmin";

    // -- Admin dashboard: marketing offers ---------------------------------
    public const string OfferCreatedByAdmin = "OfferCreatedByAdmin";
    public const string OfferUpdatedByAdmin = "OfferUpdatedByAdmin";
    public const string OfferStatusChangedByAdmin = "OfferStatusChangedByAdmin";

    // -- Admin dashboard: investment projects -----------------------------
    public const string InvestmentOwnershipVerifiedByAdmin = "InvestmentOwnershipVerifiedByAdmin";
    public const string InvestmentProjectCreatedByOffice = "InvestmentProjectCreatedByOffice";
    public const string InvestmentSubmittedByOffice = "InvestmentSubmittedByOffice";

    // -- Admin dashboard: investment projects (audit INV-06/07) -----------
    public const string InvestmentFinancialsChangedByAdmin = "InvestmentFinancialsChangedByAdmin";
    public const string InvestmentRiskChangedByAdmin = "InvestmentRiskChangedByAdmin";
    public const string InvestmentProgressChangedByAdmin = "InvestmentProgressChangedByAdmin";
    public const string InvestmentInterestListViewedByAdmin = "InvestmentInterestListViewedByAdmin";

    // -- Admin dashboard: service provider onboarding and management -----
    public const string ServiceProviderApplicationInfoRequestedByAdmin = "ServiceProviderApplicationInfoRequestedByAdmin";
    public const string ServiceProviderApplicationApprovedByAdmin = "ServiceProviderApplicationApprovedByAdmin";
    public const string ServiceProviderApplicationRejectedByAdmin = "ServiceProviderApplicationRejectedByAdmin";
    public const string ServiceProviderUpdatedByAdmin = "ServiceProviderUpdatedByAdmin";
    public const string ServiceProviderSuspendedByAdmin = "ServiceProviderSuspendedByAdmin";
    public const string ServiceProviderReactivatedByAdmin = "ServiceProviderReactivatedByAdmin";
    public const string ServiceProviderRevokedByAdmin = "ServiceProviderRevokedByAdmin";
    public const string ServiceProviderVerificationChangedByAdmin = "ServiceProviderVerificationChangedByAdmin";
    public const string AgencyVerificationChangedByAdmin = "AgencyVerificationChangedByAdmin";
    public const string FoundingOfficeGrantedByAdmin = "FoundingOfficeGrantedByAdmin";

    // -- Public leads (buy/rent requests without an account) --------------
    public const string LeadSubmitted = "LeadSubmitted";
    public const string LeadEscalated = "LeadEscalated";
    public const string LeadClosedAfterGrace = "LeadClosedAfterGrace";
    public const string LeadClosedByAdmin = "LeadClosedByAdmin";
    public const string LeadReopenedByAdmin = "LeadReopenedByAdmin";
    public const string LeadFlaggedUnhandled = "LeadFlaggedUnhandled";
    public const string LeadResponseTargetBreached = "LeadResponseTargetBreached";
    public const string LeadRedistributedByAdmin = "LeadRedistributedByAdmin";
    public const string LeadMarketingConsentWithdrawn = "LeadMarketingConsentWithdrawn";
    public const string LeadPersonalDataErased = "LeadPersonalDataErased";
    public const string LeadOfficeBlockedByAdmin = "LeadOfficeBlockedByAdmin";
    public const string LeadOfficeUnblockedByAdmin = "LeadOfficeUnblockedByAdmin";
    public const string SocialLinkChangedByAdmin = "SocialLinkChangedByAdmin";

    // -- Home page campaign cards ------------------------------------------
    public const string HomeCardSavedByAdmin = "HomeCardSavedByAdmin";
    public const string HomeCardPublishedByAdmin = "HomeCardPublishedByAdmin";
    public const string HomeCardPausedByAdmin = "HomeCardPausedByAdmin";
    public const string HomeCardArchivedByAdmin = "HomeCardArchivedByAdmin";
    public const string HomeCardDeletedByAdmin = "HomeCardDeletedByAdmin";

    public const string FoundingOfficeRevokedByAdmin = "FoundingOfficeRevokedByAdmin";
    public const string FoundingOfficeTargetChangedByAdmin = "FoundingOfficeTargetChangedByAdmin";

    // -- Admin dashboard: service requests and service reviews -----------
    public const string ServiceRequestOutcomeSetByAdmin = "ServiceRequestOutcomeSetByAdmin";
    public const string ServiceReviewHiddenByAdmin = "ServiceReviewHiddenByAdmin";
    public const string ServiceReviewUnhiddenByAdmin = "ServiceReviewUnhiddenByAdmin";
    public const string ServiceReviewReportResolvedByAdmin = "ServiceReviewReportResolvedByAdmin";

    // -- Admin dashboard: listing reports (moderation) --------------------
    // One row per admin decision on a report. Listing take-down/restore from a report also writes
    // the existing ListingTakenDownByAdmin / ListingRestoredByAdmin rows through IAdminListingService.
    public const string ListingReportReviewStartedByAdmin = "ListingReportReviewStartedByAdmin";
    public const string ListingReportAssignedByAdmin = "ListingReportAssignedByAdmin";
    public const string ListingReportPriorityChangedByAdmin = "ListingReportPriorityChangedByAdmin";
    public const string ListingReportInfoRequestedByAdmin = "ListingReportInfoRequestedByAdmin";
    public const string ListingReportActionRequiredByAdmin = "ListingReportActionRequiredByAdmin";
    public const string ListingReportClosedByAdmin = "ListingReportClosedByAdmin";
    public const string ListingReportReopenedByAdmin = "ListingReportReopenedByAdmin";
}
