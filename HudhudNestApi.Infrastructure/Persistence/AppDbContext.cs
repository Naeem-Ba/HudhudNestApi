using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using HudhudNestApi.Application.Common.Caching;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Audit.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Translations;
using HudhudNestApi.Domain.Messaging.Entities;
using HudhudNestApi.Domain.Plans.Entities;
using HudhudNestApi.Domain.Users.Entities;
using IdentityApplicationRole = HudhudNestApi.Infrastructure.Identity.Entities.ApplicationRole;
using HudhudNestApi.Domain.Auth.Entities;
using HudhudNestApi.Domain.Notifications.Entities;
using HudhudNestApi.Domain.Bookings.Entities;
using HudhudNestApi.Domain.Reviews.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Transactions.Entities;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Search.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Infrastructure.Administration;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Security.DataProtection;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.AppUpdates.Entities;
using HudhudNestApi.Domain.Marketing.Entities;
using HudhudNestApi.Domain.SocialDistribution.Entities;
using HudhudNestApi.Domain.Valuation.Entities;



namespace HudhudNestApi.Infrastructure.Persistence;

/// <summary>
/// Main database context.
/// Inherits IdentityDbContext with Guid PKs for User and Role.
/// Auto-stamps UpdatedAt on SaveChanges.
/// Global soft-delete filter applied to all BaseEntity types.
/// </summary>
public sealed class AppDbContext
    : IdentityDbContext<ApplicationUser, IdentityApplicationRole, Guid>
{
    private readonly IDataProtectionProvider _dataProtectionProvider;
    private readonly IOutputCacheStore? _outputCacheStore;

    /// <summary>Set by administrative code around a save that changes a governorate; see <see cref="JurisdictionGuard"/>.</summary>
    internal JurisdictionContext? Jurisdiction { get; set; }

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        IDataProtectionProvider dataProtectionProvider,
        IOutputCacheStore? outputCacheStore = null)
        : base(options)
    {
        _dataProtectionProvider = dataProtectionProvider;
        _outputCacheStore = outputCacheStore;
    }

    public AppDbContext(DbContextOptions<AppDbContext> options)
        : this(options, new EphemeralDataProtectionProvider())
    {
    }

    // -- DbSets --------------------------------------------------
    public DbSet<UserAccount> UserAccounts => Set<UserAccount>();
    public DbSet<Agency> Agencies => Set<Agency>();
    public DbSet<AgencyInvitation> AgencyInvitations => Set<AgencyInvitation>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<PlanRequest> PlanRequests => Set<PlanRequest>();
    public DbSet<ExtraListingRequest> ExtraListingRequests => Set<ExtraListingRequest>();
    public DbSet<Property> Properties => Set<Property>();
    public DbSet<PropertyPriceHistory> PropertyPriceHistories => Set<PropertyPriceHistory>();
    public DbSet<PropertyImage> PropertyImages => Set<PropertyImage>();
    public DbSet<PropertyVideo> PropertyVideos => Set<PropertyVideo>();
    public DbSet<Amenity> Amenities => Set<Amenity>();
    public DbSet<PropertyAmenity> PropertyAmenities => Set<PropertyAmenity>();
    public DbSet<ListingTranslation> ListingTranslations => Set<ListingTranslation>();
    public DbSet<TranslationMonthlyUsage> TranslationMonthlyUsages => Set<TranslationMonthlyUsage>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<PhoneOtpChallenge> PhoneOtpChallenges => Set<PhoneOtpChallenge>();
    public DbSet<ContactMessage> ContactMessages => Set<ContactMessage>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<SurveyResponse> SurveyResponses => Set<SurveyResponse>();
    public DbSet<MarketingEvent> MarketingEvents => Set<MarketingEvent>();
    public DbSet<PropertyShareEvent> PropertyShareEvents => Set<PropertyShareEvent>();
    public DbSet<ListingViewEvent> ListingViewEvents => Set<ListingViewEvent>();
    public DbSet<ListingViewCounter> ListingViewCounters => Set<ListingViewCounter>();
    public DbSet<PropertyAttributionEvent> PropertyAttributionEvents => Set<PropertyAttributionEvent>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<DeviceToken> DeviceTokens => Set<DeviceToken>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<VisitRequest> VisitRequests => Set<VisitRequest>();
    public DbSet<PropertyReview> PropertyReviews => Set<PropertyReview>();
    public DbSet<UserRating> UserRatings => Set<UserRating>();
    public DbSet<AgencyRating> AgencyRatings => Set<AgencyRating>();
    public DbSet<AgencyVerificationEvent> AgencyVerificationEvents => Set<AgencyVerificationEvent>();
    public DbSet<AgencyProfileEvent> AgencyProfileEvents => Set<AgencyProfileEvent>();
    public DbSet<AgencyProfileDailyStat> AgencyProfileDailyStats => Set<AgencyProfileDailyStat>();
    public DbSet<AgencyBranch> AgencyBranches => Set<AgencyBranch>();
    public DbSet<FoundingOfficeBadge> FoundingOfficeBadges => Set<FoundingOfficeBadge>();
    public DbSet<FoundingOfficeEvent> FoundingOfficeEvents => Set<FoundingOfficeEvent>();
    public DbSet<FoundingOfficeRegionalTarget> FoundingOfficeRegionalTargets => Set<FoundingOfficeRegionalTarget>();
    public DbSet<HudhudNestApi.Domain.Leads.PublicLead> PublicLeads => Set<HudhudNestApi.Domain.Leads.PublicLead>();
    public DbSet<HudhudNestApi.Domain.Leads.LeadAssignment> LeadAssignments => Set<HudhudNestApi.Domain.Leads.LeadAssignment>();
    public DbSet<HudhudNestApi.Domain.Leads.LeadAssignmentNote> LeadAssignmentNotes => Set<HudhudNestApi.Domain.Leads.LeadAssignmentNote>();
    public DbSet<HudhudNestApi.Domain.Leads.LeadLifecycleEvent> LeadLifecycleEvents => Set<HudhudNestApi.Domain.Leads.LeadLifecycleEvent>();
    public DbSet<HudhudNestApi.Domain.Leads.LeadStatusEvent> LeadStatusEvents => Set<HudhudNestApi.Domain.Leads.LeadStatusEvent>();
    public DbSet<HudhudNestApi.Domain.Leads.AgencyCoverageArea> AgencyCoverageAreas => Set<HudhudNestApi.Domain.Leads.AgencyCoverageArea>();
    public DbSet<HudhudNestApi.Domain.Site.SiteSocialLink> SiteSocialLinks => Set<HudhudNestApi.Domain.Site.SiteSocialLink>();
    public DbSet<HudhudNestApi.Domain.Marketing.Entities.HomeCard> HomeCards => Set<HudhudNestApi.Domain.Marketing.Entities.HomeCard>();
    public DbSet<HudhudNestApi.Domain.Marketing.Entities.HomeCardTranslation> HomeCardTranslations => Set<HudhudNestApi.Domain.Marketing.Entities.HomeCardTranslation>();
    public DbSet<HudhudNestApi.Domain.Marketing.Entities.HomeCardEvent> HomeCardEvents => Set<HudhudNestApi.Domain.Marketing.Entities.HomeCardEvent>();
    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<Governorate> Governorates => Set<Governorate>();
    public DbSet<District> Districts => Set<District>();
    public DbSet<Neighborhood> Neighborhoods => Set<Neighborhood>();
    public DbSet<PropertyType> PropertyTypes => Set<PropertyType>();
    public DbSet<LocationSuggestion> LocationSuggestions => Set<LocationSuggestion>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<LocationAlias> LocationAliases => Set<LocationAlias>();
    public DbSet<LocationChange> LocationChanges => Set<LocationChange>();
    public DbSet<LocationRequest> LocationRequests => Set<LocationRequest>();
    public DbSet<LocationImportBatch> LocationImportBatches => Set<LocationImportBatch>();
    public DbSet<LocationPolicySettings> LocationPolicySettings => Set<LocationPolicySettings>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<SavedSearch> SavedSearches => Set<SavedSearch>();
    public DbSet<HudhudNestApi.Domain.Demand.Entities.PropertySearchRequest> PropertySearchRequests => Set<HudhudNestApi.Domain.Demand.Entities.PropertySearchRequest>();
    public DbSet<HudhudNestApi.Domain.Growth.Entities.GrowthEvent> GrowthEvents => Set<HudhudNestApi.Domain.Growth.Entities.GrowthEvent>();
    public DbSet<HudhudNestApi.Domain.Referrals.Entities.ReferralCode> ReferralCodes => Set<HudhudNestApi.Domain.Referrals.Entities.ReferralCode>();
    public DbSet<HudhudNestApi.Domain.Referrals.Entities.Referral> Referrals => Set<HudhudNestApi.Domain.Referrals.Entities.Referral>();
    public DbSet<HudhudNestApi.Domain.Pricing.AreaPriceStat> AreaPriceStats => Set<HudhudNestApi.Domain.Pricing.AreaPriceStat>();
    public DbSet<HudhudNestApi.Domain.Demand.Entities.SearchRequestMatch> SearchRequestMatches => Set<HudhudNestApi.Domain.Demand.Entities.SearchRequestMatch>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<ConsentRecord> ConsentRecords => Set<ConsentRecord>();
    public DbSet<HudhudNestApi.Domain.Newsletter.Entities.NewsletterSubscription> NewsletterSubscriptions => Set<HudhudNestApi.Domain.Newsletter.Entities.NewsletterSubscription>();
    public DbSet<HudhudNestApi.Domain.Newsletter.Entities.NewsletterConsentEvent> NewsletterConsentEvents => Set<HudhudNestApi.Domain.Newsletter.Entities.NewsletterConsentEvent>();
    public DbSet<HudhudNestApi.Domain.Compliance.Entities.LegalHold> LegalHolds => Set<HudhudNestApi.Domain.Compliance.Entities.LegalHold>();

    // HudhudNest Services Marketplace
    public DbSet<ServiceProvider> ServiceProviders => Set<ServiceProvider>();
    public DbSet<ServiceOffering> ServiceOfferings => Set<ServiceOffering>();
    public DbSet<ServiceRequest> ServiceRequests => Set<ServiceRequest>();
    public DbSet<ServiceRequestStatusHistory> ServiceRequestStatusHistories => Set<ServiceRequestStatusHistory>();
    public DbSet<ServiceRequestDocument> ServiceRequestDocuments => Set<ServiceRequestDocument>();
    public DbSet<ServiceRequestMessage> ServiceRequestMessages => Set<ServiceRequestMessage>();
    public DbSet<ServiceReview> ServiceReviews => Set<ServiceReview>();
    public DbSet<ServiceReviewReport> ServiceReviewReports => Set<ServiceReviewReport>();
    public DbSet<ServiceProviderApplication> ServiceProviderApplications => Set<ServiceProviderApplication>();
    public DbSet<ServiceProviderEvent> ServiceProviderEvents => Set<ServiceProviderEvent>();
    public DbSet<HudhudNestApi.Domain.Moderation.Entities.ListingReport> ListingReports => Set<HudhudNestApi.Domain.Moderation.Entities.ListingReport>();
    public DbSet<HudhudNestApi.Domain.Moderation.Entities.ListingReportEvent> ListingReportEvents => Set<HudhudNestApi.Domain.Moderation.Entities.ListingReportEvent>();

    // Social Distribution Domain (Phase 3)
    public DbSet<SocialChannel> SocialChannels => Set<SocialChannel>();
    public DbSet<SocialAccount> SocialAccounts => Set<SocialAccount>();
    public DbSet<SocialPublication> SocialPublications => Set<SocialPublication>();
    public DbSet<SocialPostContent> SocialPostContents => Set<SocialPostContent>();
    public DbSet<SocialPublicationStatusHistory> SocialPublicationStatusHistories => Set<SocialPublicationStatusHistory>();

    // Provinces & Distribution Rules (Phase 4)
    public DbSet<DistributionRule> DistributionRules => Set<DistributionRule>();
    public DbSet<DistributionRun> DistributionRuns => Set<DistributionRun>();

    // Queue + Background Workers (Phase 6) / Social Media Asset Generation (Phase 7)
    public DbSet<SocialPublicationDeadLetter> SocialPublicationDeadLetters => Set<SocialPublicationDeadLetter>();
    public DbSet<SocialMediaAsset> SocialMediaAssets => Set<SocialMediaAsset>();

    // Short-Stay Accommodation subsystem
    public DbSet<AccommodationType> AccommodationTypes => Set<AccommodationType>();
    public DbSet<ShortStayListing> ShortStayListings => Set<ShortStayListing>();
    public DbSet<ShortStayFavorite> ShortStayFavorites => Set<ShortStayFavorite>();
    public DbSet<RoomType> ShortStayRoomTypes => Set<RoomType>();
    public DbSet<AccommodationUnit> AccommodationUnits => Set<AccommodationUnit>();
    public DbSet<PricingRule> ShortStayPricingRules => Set<PricingRule>();
    public DbSet<MinimumStayRule> ShortStayMinimumStayRules => Set<MinimumStayRule>();
    public DbSet<UnitBookingRange> UnitBookingRanges => Set<UnitBookingRange>();
    public DbSet<ShortStayListingAmenity> ShortStayListingAmenities => Set<ShortStayListingAmenity>();
    public DbSet<ShortStayListingPhoto> ShortStayListingPhotos => Set<ShortStayListingPhoto>();
    public DbSet<Booking> ShortStayBookings => Set<Booking>();
    public DbSet<BookingMessage> ShortStayBookingMessages => Set<BookingMessage>();
    public DbSet<ShortStayReview> ShortStayReviews => Set<ShortStayReview>();
    public DbSet<HostVerificationRecord> HostVerificationRecords => Set<HostVerificationRecord>();

    // App Update Management (Phase 1)
    public DbSet<AppRelease> AppReleases => Set<AppRelease>();

    // Investment Discovery module (Phase 1)
    public DbSet<InvestmentProject> InvestmentProjects => Set<InvestmentProject>();
    public DbSet<InvestmentProjectFinancials> InvestmentProjectFinancials => Set<InvestmentProjectFinancials>();
    public DbSet<InvestmentRiskAssessment> InvestmentRiskAssessments => Set<InvestmentRiskAssessment>();
    public DbSet<InvestmentDocument> InvestmentDocuments => Set<InvestmentDocument>();
    public DbSet<InvestmentUpdate> InvestmentUpdates => Set<InvestmentUpdate>();
    public DbSet<InvestmentWatchlistItem> InvestmentWatchlistItems => Set<InvestmentWatchlistItem>();
    public DbSet<InvestmentInterest> InvestmentInterests => Set<InvestmentInterest>();

    // Valuation module (Stage 2 domain, Stage 5+6 persistence, Stage 9 consent).
    public DbSet<ValuationInquiry> ValuationInquiries => Set<ValuationInquiry>();
    public DbSet<ValuationOfficeInvitation> ValuationOfficeInvitations => Set<ValuationOfficeInvitation>();
    public DbSet<ValuationOfficeResponse> ValuationOfficeResponses => Set<ValuationOfficeResponse>();
    public DbSet<ValuationContactConsent> ValuationContactConsents => Set<ValuationContactConsent>();

    // Electronic payments (orders, provider ledger, webhooks, outbox, entitlements, subscriptions, invoices, audit).
    public DbSet<PaymentOrder> PaymentOrders => Set<PaymentOrder>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<PaymentRefund> PaymentRefunds => Set<PaymentRefund>();
    public DbSet<PaymentWebhookEvent> PaymentWebhookEvents => Set<PaymentWebhookEvent>();
    public DbSet<PaymentOutboxMessage> PaymentOutbox => Set<PaymentOutboxMessage>();
    public DbSet<PaymentEntitlement> PaymentEntitlements => Set<PaymentEntitlement>();
    public DbSet<PaymentSubscription> PaymentSubscriptions => Set<PaymentSubscription>();
    public DbSet<PaymentInvoice> PaymentInvoices => Set<PaymentInvoice>();
    public DbSet<PaymentAuditLog> PaymentAuditLogs => Set<PaymentAuditLog>();
    public DbSet<PaymentProviderSetting> PaymentProviderSettings => Set<PaymentProviderSetting>();
    public DbSet<HudhudNestApi.Infrastructure.Payments.PaymentNumberCounter> PaymentNumberCounters => Set<HudhudNestApi.Infrastructure.Payments.PaymentNumberCounter>();

    // Hudhud AI assistant (Stage 0)
    public DbSet<HudhudNestApi.Domain.Ai.Entities.AiConversation> AiConversations => Set<HudhudNestApi.Domain.Ai.Entities.AiConversation>();
    public DbSet<HudhudNestApi.Domain.Ai.Entities.AiMessage> AiMessages => Set<HudhudNestApi.Domain.Ai.Entities.AiMessage>();
    public DbSet<HudhudNestApi.Domain.Ai.Entities.AiUsageDay> AiUsageDays => Set<HudhudNestApi.Domain.Ai.Entities.AiUsageDay>();
    public DbSet<AdministrativeAssignment> AdministrativeAssignments => Set<AdministrativeAssignment>();
    public DbSet<AdministrativeAccessRequest> AdministrativeAccessRequests => Set<AdministrativeAccessRequest>();
    public DbSet<AdministrativeDecision> AdministrativeDecisions => Set<AdministrativeDecision>();
    public DbSet<AdministrativeDecisionReason> AdministrativeDecisionReasons => Set<AdministrativeDecisionReason>();
    public DbSet<AdministrativeRestriction> AdministrativeRestrictions => Set<AdministrativeRestriction>();
    public DbSet<JurisdictionChange> JurisdictionChanges => Set<JurisdictionChange>();
    public DbSet<ConflictOfInterestReferral> ConflictOfInterestReferrals => Set<ConflictOfInterestReferral>();
    public DbSet<ModerationCase> ModerationCases => Set<ModerationCase>();

    // -- Model Configuration -------------------------------------
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder); // ? REQUIRED: configures Identity tables

        // Load all IEntityTypeConfiguration<T> classes from this assembly
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // SPA-000001… reference numbers for provider applications (see ServiceProviderApplication.Number).
        builder.HasSequence<long>(Configurations.ServiceProviderApplicationConfiguration.NumberSequence);
        // RPT-000001… reference numbers for listing reports (see ListingReport.Number).
        builder.HasSequence<long>(Configurations.ListingReportConfiguration.NumberSequence);
        // RD-000001… reference numbers for administrative decisions.
        builder.HasSequence<long>(Configurations.AdministrationSchema.DecisionNumberSequence);

        // -- Rename Identity tables to clean English names -------
        builder.Entity<ApplicationUser>().ToTable("Users");
        builder.Entity<IdentityApplicationRole>().ToTable("Roles");
        builder.Entity<IdentityUserRole<Guid>>().ToTable("UserRoles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("RoleClaims");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens");

        ConfigureEncryptedUserFields(builder);
        ConfigureEncryptedUserAccountFields(builder);
        ConfigureEncryptedSocialAccountFields(builder);
        ConfigureEncryptedPhoneOtpChallengeFields(builder);

        // -- Global soft-delete filter ---------------------------
        // Automatically excludes IsDeleted=true from ALL queries.
        // Override with .IgnoreQueryFilters() when you need deleted records.
        builder.Entity<Property>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<PropertyImage>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<Amenity>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<Message>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ContactMessage>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<Lead>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<Offer>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<SurveyResponse>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<MarketingEvent>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<PropertyShareEvent>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<PropertyAttributionEvent>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ApplicationUser>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<Notification>().HasQueryFilter(n => !n.IsDeleted);
        builder.Entity<VisitRequest>().HasQueryFilter(v => !v.IsDeleted);
        builder.Entity<PropertyReview>().HasQueryFilter(r => !r.IsDeleted);
        builder.Entity<UserRating>().HasQueryFilter(r => !r.IsDeleted);
        builder.Entity<Transaction>().HasQueryFilter(e => !e.IsDeleted);

        // Short-Stay Accommodation: added alongside the plan-quota fix (a deleted listing
        // must stop being reachable/countable the same way a deleted Property already is —
        // see IActiveListingCounter).
        builder.Entity<ShortStayListing>().HasQueryFilter(e => !e.IsDeleted);

        // Photos and amenity links belong to one listing and nothing else points at them, so they
        // follow the listing's filter the way Favorite follows Property's (EF warned at model build
        // time, and a query on them alone still returned rows of deleted listings).
        // RoomType -> AccommodationUnit deliberately does NOT: Booking requires its unit, and a
        // booking (money, dates, history) must stay readable after its listing is deleted -- see
        // BookingRepository, which reads that chain with the listing filter off. EF still reports
        // ShortStayListing -> RoomType at model build; that warning is accepted for this reason.
        builder.Entity<ShortStayListingPhoto>().HasQueryFilter(p => !p.ShortStayListing.IsDeleted);
        builder.Entity<ShortStayListingAmenity>().HasQueryFilter(a => !a.ShortStayListing.IsDeleted && !a.Amenity.IsDeleted);

        // QA Phase 9 (P9-D01): pricing and minimum-stay rules are replaced as a set (RemoveRange then AddRange),
        // and SaveChanges turns that Remove into a soft delete. Without a filter the replaced rows kept
        // pricing every booking, and a host could never remove a seasonal price or a minimum stay.
        builder.Entity<PricingRule>().HasQueryFilter(r => !r.IsDeleted);
        builder.Entity<MinimumStayRule>().HasQueryFilter(r => !r.IsDeleted);

        builder.Entity<Favorite>().HasQueryFilter(favorite => !favorite.Property.IsDeleted);

        // QA Phase 12 (P12-D11): deleting a saved search is a soft delete (SaveChanges turns the Remove into
        // IsDeleted=true), but without a filter the row stayed in "my searches", kept being matched and
        // notified, and counted toward the per-user cap.
        builder.Entity<SavedSearch>().HasQueryFilter(s => !s.IsDeleted);

        // Translations follow their listing: a soft-deleted listing's translations are unreachable through EF too.
        builder.Entity<ListingTranslation>().HasQueryFilter(t =>
            (t.PropertyId == null || (t.Property != null && !t.Property.IsDeleted)) &&
            (t.ShortStayListingId == null || (t.ShortStayListing != null && !t.ShortStayListing.IsDeleted)));

        builder.Entity<PropertyAmenity>().HasQueryFilter(propertyAmenity => !propertyAmenity.Property.IsDeleted && !propertyAmenity.Amenity.IsDeleted);

        builder.Entity<RefreshToken>().HasQueryFilter(refreshToken => !refreshToken.User.IsDeleted);

        builder.Entity<DataProtectionKey>().ToTable("DataProtectionKeys");

        // HudhudNest Services Marketplace
        builder.Entity<ServiceProvider>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ServiceOffering>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ServiceRequest>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ServiceRequestStatusHistory>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ServiceRequestDocument>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ServiceRequestMessage>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<BookingMessage>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ServiceReview>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ServiceProviderApplication>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<ServiceProviderEvent>().HasQueryFilter(e => !e.IsDeleted);

        // Social Distribution Domain (Phase 3)
        builder.Entity<SocialChannel>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<SocialAccount>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<SocialPublication>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<SocialPostContent>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<SocialPublicationStatusHistory>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<DistributionRule>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<DistributionRun>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<SocialPublicationDeadLetter>().HasQueryFilter(e => !e.IsDeleted);
        builder.Entity<SocialMediaAsset>().HasQueryFilter(e => !e.IsDeleted);
    }


    private void ConfigureEncryptedUserFields(ModelBuilder builder)
    {
        var user = builder.Entity<ApplicationUser>();

        user.Property(u => u.PhoneNumber)
            .HasMaxLength(1024)
            .HasConversion(new DataProtectionStringConverter(
                _dataProtectionProvider,
                SensitiveDataProtectionPurposes.UserPhoneNumber));

        user.Property(
                u => u.PhoneNumberLookupHash)
            .HasMaxLength(64);

        user.HasIndex(
                u => u.PhoneNumberLookupHash)
            .IsUnique();

    }

    private void ConfigureEncryptedUserAccountFields(
    ModelBuilder builder)
    {
        var account = builder.Entity<UserAccount>();

        account.Property(u => u.WhatsAppNumber)
            .HasMaxLength(1024)
            .HasConversion(new DataProtectionStringConverter(
                _dataProtectionProvider,
                SensitiveDataProtectionPurposes.UserWhatsAppNumber));

        account.Property(u => u.TaxNumber)
            .HasMaxLength(1024)
            .HasConversion(new DataProtectionStringConverter(
                _dataProtectionProvider,
                SensitiveDataProtectionPurposes.UserTaxNumber));

        // ✅ جديد — نبذة تعريفية + عنوان/تواصل بالملف الشخصي العام. غير مشفَّرة
        // عمداً (بعكس WhatsAppNumber/TaxNumber أعلاه): المستخدم يكتبها بنفسه
        // ليعرضها علنًا لأي زائر، فلا معنى لتشفيرها في قاعدة البيانات.
        account.Property(u => u.Bio)
            .HasMaxLength(2000);

        account.Property(u => u.ContactInfo)
            .HasMaxLength(500);

        // ✅ جديد — يخزّن Cloudinary PublicId لصورة الحساب الحالية كي نستطيع
        // حذفها من التخزين السحابي عند رفع صورة جديدة (نفس نمط PropertyImage.PublicId).
        // غير مشفَّر: ليس بيانًا حساسًا، وهو معرّف داخلي لمزوّد التخزين فقط.
        account.Property(u => u.ProfileImagePublicId)
            .HasMaxLength(300);
    }

    /// <summary>
    /// SocialAccount.CredentialReference is encrypted at rest even though it is only ever meant
    /// to hold an opaque secret-manager reference, never a raw token (see SocialAccount's
    /// remarks) — defense in depth for the day an operator pastes something more sensitive by
    /// mistake. Same converter/pattern as WhatsAppNumber/TaxNumber above.
    /// </summary>
    private void ConfigureEncryptedSocialAccountFields(ModelBuilder builder)
    {
        builder.Entity<HudhudNestApi.Domain.SocialDistribution.Entities.SocialAccount>()
            .Property(a => a.CredentialReference)
            .HasMaxLength(1024)
            .HasConversion(new DataProtectionStringConverter(
                _dataProtectionProvider,
                SensitiveDataProtectionPurposes.SocialAccountCredentialReference));
    }

    /// <summary>
    /// The number an OTP was sent to is kept only to complete the flow (registration and number
    /// change write it to the account), so it is encrypted like Users.PhoneNumber; searches use
    /// PhoneNumberLookupHash. Rows written before this still hold the number itself and stay
    /// readable (the converter falls back to plaintext) until the retention job deletes them.
    /// </summary>
    private void ConfigureEncryptedPhoneOtpChallengeFields(ModelBuilder builder)
    {
        builder.Entity<PhoneOtpChallenge>()
            .Property(c => c.NormalizedPhoneNumber)
            .HasConversion((Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter)new DataProtectionStringConverter(
                _dataProtectionProvider,
                SensitiveDataProtectionPurposes.PhoneOtpChallengeNumber));
    }

    // -- Auto-stamp UpdatedAt on every save ----------------------
    public override async Task<int> SaveChangesAsync(
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var propertyCacheDirty = false;

        foreach (var entry in ChangeTracker.Entries())
        {
            // Stamp UpdatedAt on any modified entity that has the property
            if (entry.State == EntityState.Modified)
            {
                var updatedAt = entry.Properties
                    .FirstOrDefault(p => p.Metadata.Name == "UpdatedAt");
                if (updatedAt is not null)
                    updatedAt.CurrentValue = now;
            }

            // Intercept hard-delete and convert to soft-delete
            if (entry.State == EntityState.Deleted)
            {
                var isDeleted = entry.Properties
                    .FirstOrDefault(p => p.Metadata.Name == "IsDeleted");
                if (isDeleted is not null)
                {
                    entry.State = EntityState.Modified;
                    isDeleted.CurrentValue = true;

                    // A soft-deleted image must not keep occupying the "one main image per
                    // property" unique index (it ignores IsDeleted); otherwise the next upload or
                    // promotion on that listing fails with a 500.
                    if (entry.Entity is PropertyImage deletedImage)
                        deletedImage.IsMain = false;

                    var deletedAt = entry.Properties
                        .FirstOrDefault(p => p.Metadata.Name == "DeletedAt");
                    if (deletedAt is not null)
                        deletedAt.CurrentValue = now;
                }
            }

            // Output-cache invalidation (see PropertiesController's [OutputCache] policies on
            // GetAll/GetById, and OutputCacheRegistration). A Property row, its images, or its
            // amenity links changing in ANY way -- a new listing, an edit, publish/unpublish, an
            // image upload/delete, a soft-delete above -- must not be served stale from the
            // public list/detail cache for the rest of that policy's TTL. Checked after the
            // soft-delete flip above so a deleted row is correctly seen as Modified here, not
            // Deleted; EvictByTagAsync below is cheap (a no-op tag miss) when nothing is cached
            // yet, so there is no cost to checking broadly rather than trying to enumerate every
            // write path precisely.
            if (entry.Entity is Property or PropertyImage or PropertyAmenity &&
                entry.State is EntityState.Added or EntityState.Modified)
            {
                propertyCacheDirty = true;
            }

            // A listing video appearing, being replaced or removed changes the detail page's video and the
            // lists' HasVideo flag. PropertyVideo rows are really deleted (no IsDeleted), so any state counts.
            if (entry.Entity is PropertyVideo && entry.State is not EntityState.Unchanged and not EntityState.Detached)
                propertyCacheDirty = true;
        }

        await JurisdictionGuard.ApplyAsync(this, ChangeTracker.Entries().ToList(), now, cancellationToken);

        var result = await base.SaveChangesAsync(cancellationToken);

        if (propertyCacheDirty && _outputCacheStore is not null)
        {
            await _outputCacheStore.EvictByTagAsync(OutputCacheTags.Properties, cancellationToken);
        }

        return result;
    }
}

