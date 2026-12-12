using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using HudhudNestApi.Application.Admin.Interfaces;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Analytics.Interfaces;
using HudhudNestApi.Application.AppUpdates.Interfaces;
using HudhudNestApi.Application.Bookings.Interfaces;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Contact.Interfaces;
using HudhudNestApi.Application.Currencies.Interfaces;
using HudhudNestApi.Application.Favorites.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Marketing.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Infrastructure.Notifications.Push;
using HudhudNestApi.Application.Plans.Interfaces;
using HudhudNestApi.Application.Reviews.Interfaces;
using HudhudNestApi.Application.Reviews.Services;
using HudhudNestApi.Application.Search.Interfaces;
using HudhudNestApi.Application.Services.Interfaces;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Application.Users.Messaging.Interfaces;
using HudhudNestApi.Application.ShortStay.Interfaces;
using HudhudNestApi.Application.ShortStay.Services;
using HudhudNestApi.Application.Valuation.Interfaces;
using HudhudNestApi.Infrastructure.Admin;
using HudhudNestApi.Infrastructure.Analytics;
using HudhudNestApi.Infrastructure.AppUpdates;
using HudhudNestApi.Infrastructure.Bookings;
using HudhudNestApi.Infrastructure.Investments;
using HudhudNestApi.Infrastructure.Listings;
using HudhudNestApi.Infrastructure.Notifications;
using HudhudNestApi.Infrastructure.Reviews;
using HudhudNestApi.Infrastructure.Search;
using HudhudNestApi.Infrastructure.Services;
using HudhudNestApi.Infrastructure.ShortStay;
using HudhudNestApi.Infrastructure.Valuation;

namespace HudhudNestApi.Infrastructure.Repositories;

internal static class RepositoryInfrastructureRegistration
{
    public static IServiceCollection AddRepositoryInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Plan-driven (BACKEND-ISSUES.md §B-3) — depends on the scoped IPlanRepository and
        // IAgencyRepository below, so this must be Scoped too, not Singleton (a singleton
        // capturing a scoped dependency is a DI captive-dependency bug).
        services.AddScoped<IListingQuotaPolicy, ListingQuotaPolicy>();

        // Sums Property + ShortStayListing (the listing types that draw from the shared plan
        // quota) — depends on IPropertyRepository/IShortStayListingRepository/IAgencyRepository
        // below, so registered after them for readability (order does not affect DI resolution).
        services.AddScoped<IActiveListingCounter, ActiveListingCounter>();

        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<HudhudNestApi.Application.Notifications.Preferences.INotificationPreferenceStore, NotificationPreferenceStore>();
        services.AddScoped<HudhudNestApi.Application.Notifications.Preferences.NotificationPreferenceService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IRecipientLanguageResolver, RecipientLanguageResolver>();
        services.AddScoped<IDeviceTokenService, DeviceTokenService>();
        services.AddScoped<IPushNotificationDispatcher, PushNotificationDispatcher>();
        services.Configure<PushOptions>(configuration.GetSection(PushOptions.SectionName));
        services.Configure<ListingRankingOptions>(configuration.GetSection(ListingRankingOptions.SectionName));
        services.Configure<HudhudNestApi.Application.Valuation.ValuationOptions>(configuration.GetSection(HudhudNestApi.Application.Valuation.ValuationOptions.SectionName));
        services.AddHttpClient(FcmPushSender.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(4));
        // Singleton: the sender caches its OAuth access token. Without FCM credentials the
        // no-op sender is used and only the in-app (SignalR) notification is delivered.
        services.AddSingleton<IPushSender>(sp =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PushOptions>>();
            return options.Value.IsConfigured
                ? ActivatorUtilities.CreateInstance<FcmPushSender>(sp)
                : new NullPushSender();
        });
        services.AddScoped<IAdminUserQueryRepository, AdminUserQueryRepository>();
        services.AddScoped<IAdminPaymentRequestQueryRepository, AdminPaymentRequestQueryRepository>();
        services.AddScoped<IAdminIdentityService, AdminIdentityService>();
        services.AddScoped<IAdminActionNotifier, AdminActionEmailNotifier>();
        services.AddScoped<IPropertyGeoSearchRepository, PropertyGeoSearchRepository>();
        services.AddScoped<IAnalyticsReadRepository, AnalyticsReadRepository>();
        services.AddScoped<IPropertyReadRepository, PropertyReadRepository>();
        services.AddScoped<IVisitRepository, VisitRepository>();
        services.AddScoped<IPropertyReviewRepository, PropertyReviewRepository>();
        services.AddScoped<IUserRatingRepository, UserRatingRepository>();
        services.AddScoped<HudhudNestApi.Application.Agencies.Interfaces.IAgencyRatingRepository, HudhudNestApi.Infrastructure.Agencies.AgencyRatingRepository>();
        services.AddScoped<IPropertyRepository, PropertyRepository>();
        services.AddScoped<ICurrencyRepository, CurrencyRepository>();
        services.AddScoped<IPropertyPriceHistoryRepository, PropertyPriceHistoryRepository>();
        services.AddScoped<ISavedSearchRepository, SavedSearchRepository>();
        services.AddHostedService<SavedSearchMatchHostedService>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Listings.PriceChangeFollowerNotificationHostedService>();
        // Growth engine P2: search requests and the matcher (weights in "SearchRequests:Matching").
        services.AddOptions<HudhudNestApi.Application.Demand.Matching.SearchRequestMatchingOptions>()
            .Bind(configuration.GetSection(HudhudNestApi.Application.Demand.Matching.SearchRequestMatchingOptions.SectionName));
        services.AddScoped<HudhudNestApi.Application.Demand.Interfaces.ISearchRequestRepository, HudhudNestApi.Infrastructure.Demand.SearchRequestRepository>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Demand.SearchRequestMatchHostedService>();
        // Growth engine P4: append-only growth event log.
        services.AddScoped<HudhudNestApi.Application.Growth.IGrowthEventRecorder, HudhudNestApi.Infrastructure.Growth.GrowthEventRecorder>();
        // Growth engine P5: referrals (rules in "Referrals").
        services.AddOptions<HudhudNestApi.Application.Referrals.ReferralOptions>()
            .Bind(configuration.GetSection(HudhudNestApi.Application.Referrals.ReferralOptions.SectionName));
        services.AddScoped<HudhudNestApi.Application.Referrals.IReferralStore, HudhudNestApi.Infrastructure.Referrals.ReferralStore>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Referrals.ReferralQualificationHostedService>();
        // Growth engine P6: area price statistics and the estimator (rules in "AreaPrices").
        services.AddOptions<HudhudNestApi.Application.Pricing.AreaPriceOptions>()
            .Bind(configuration.GetSection(HudhudNestApi.Application.Pricing.AreaPriceOptions.SectionName));
        services.AddScoped<HudhudNestApi.Application.Pricing.IAreaPriceStatsReader, HudhudNestApi.Infrastructure.Pricing.AreaPriceStatsReader>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Pricing.AreaPriceStatsHostedService>();
        // Growth engine P10: admin growth overview and the daily activity rollup used for retention.
        services.AddScoped<HudhudNestApi.Application.Growth.IGrowthDashboardReader, HudhudNestApi.Infrastructure.Growth.GrowthDashboardReader>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Growth.UserActivityRollupHostedService>();
        // Growth engine P8: map points and clusters.
        services.AddScoped<HudhudNestApi.Application.Listings.Map.IPropertyMapReader, HudhudNestApi.Infrastructure.Listings.PropertyMapReader>();
        // Electronic payments (off by default: Payments:Enabled=false). Section "Payments"; provider secrets only via environment variables.
        services.AddOptions<HudhudNestApi.Application.Payments.PaymentOptions>()
            .Bind(configuration.GetSection(HudhudNestApi.Application.Payments.PaymentOptions.SectionName));
        services.AddScoped<HudhudNestApi.Application.Payments.IPaymentStore, HudhudNestApi.Infrastructure.Payments.PaymentStore>();
        services.AddScoped<HudhudNestApi.Application.Payments.IPaymentAdminQueries, HudhudNestApi.Infrastructure.Payments.PaymentAdminQueries>();
        services.AddSingleton<HudhudNestApi.Infrastructure.Payments.Providers.TestPaymentProvider>();
        services.AddSingleton<HudhudNestApi.Application.Payments.Providers.IPaymentProvider>(sp => sp.GetRequiredService<HudhudNestApi.Infrastructure.Payments.Providers.TestPaymentProvider>());
        services.AddSingleton<HudhudNestApi.Application.Payments.Providers.IPaymentProvider, HudhudNestApi.Infrastructure.Payments.Providers.StripeProviderStub>();
        services.AddSingleton<HudhudNestApi.Application.Payments.Providers.IPaymentProvider, HudhudNestApi.Infrastructure.Payments.Providers.MollieProviderStub>();
        services.AddSingleton<HudhudNestApi.Application.Payments.Providers.IPaymentProvider, HudhudNestApi.Infrastructure.Payments.Providers.PayTabsProviderStub>();
        services.AddSingleton<HudhudNestApi.Application.Payments.Providers.IPaymentProvider, HudhudNestApi.Infrastructure.Payments.Providers.EcashProviderStub>();
        services.AddSingleton<HudhudNestApi.Application.Payments.Providers.IPaymentProviderRegistry, HudhudNestApi.Infrastructure.Payments.Providers.PaymentProviderRegistry>();
        services.AddScoped<HudhudNestApi.Application.Payments.Providers.ISandboxPaymentSimulator, HudhudNestApi.Infrastructure.Payments.SandboxPaymentSimulator>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Payments.PaymentProcessingHostedService>();
        services.AddScoped<IListingFeeRepository, ListingFeeRepository>();
        services.AddScoped<IExtraListingRequestRepository, ExtraListingRequestRepository>();
        services.AddScoped<IAgencyRepository, AgencyRepository>();
        services.AddScoped<HudhudNestApi.Application.Agencies.Directory.IAgencyDirectoryReader, HudhudNestApi.Infrastructure.Agencies.AgencyDirectoryReader>();
        services.AddScoped<HudhudNestApi.Application.Agencies.Founding.IFoundingOfficeRepository, HudhudNestApi.Infrastructure.Agencies.FoundingOfficeRepository>();
        services.AddScoped<HudhudNestApi.Application.Agencies.Founding.IFoundingOfficeReader, HudhudNestApi.Infrastructure.Agencies.FoundingOfficeReader>();
        services.AddScoped<IAgencyInvitationRepository, AgencyInvitationRepository>();
        services.AddHostedService<ListingExpiryHostedService>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Plans.PlanExpiryNoticeHostedService>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Plans.AgencyPlanSuspensionHostedService>();
        services.AddScoped<HudhudNestApi.Application.Agencies.Interfaces.IAgencyListingVisibility, HudhudNestApi.Infrastructure.Plans.AgencyListingVisibilityService>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Notifications.NotificationRetentionHostedService>();
        services.AddSingleton<HudhudNestApi.Application.Listings.Views.IListingViewPolicy, HudhudNestApi.Infrastructure.Listings.ListingViewPolicy>();
        services.AddScoped<HudhudNestApi.Application.Listings.Views.IListingViewRepository, HudhudNestApi.Infrastructure.Listings.ListingViewRepository>();
        services.AddScoped<HudhudNestApi.Application.Agencies.Analytics.IAgencyAnalyticsRepository, HudhudNestApi.Infrastructure.Agencies.AgencyAnalyticsRepository>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Listings.ListingViewRetentionHostedService>();
        services.AddScoped<IPropertyImageRepository, PropertyImageRepository>();
        services.AddScoped<HudhudNestApi.Application.Listings.Videos.IPropertyVideoRepository, PropertyVideoRepository>();
        services.AddScoped<HudhudNestApi.Application.Listings.Videos.IPropertyVideoCleanup, PropertyVideoCleanup>();
        services.AddScoped<IFavoriteRepository, FavoriteRepository>();
        services.AddScoped<IConsentRecordRepository, ConsentRecordRepository>();
        services.AddScoped<HudhudNestApi.Application.Newsletter.INewsletterSubscriptionRepository, HudhudNestApi.Infrastructure.Newsletter.NewsletterSubscriptionRepository>();
        services.AddScoped<HudhudNestApi.Infrastructure.Newsletter.NewsletterLinks>();
        services.AddScoped<HudhudNestApi.Application.Newsletter.INewsletterMailer, HudhudNestApi.Infrastructure.Newsletter.NewsletterMailer>();
        services.AddScoped<HudhudNestApi.Application.Newsletter.IMarketingEmailSender, HudhudNestApi.Infrastructure.Newsletter.MarketingEmailSender>();
        services.AddScoped<HudhudNestApi.Application.Compliance.ILegalHoldRepository, HudhudNestApi.Infrastructure.Compliance.LegalHoldRepository>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Compliance.ComplianceRetentionHostedService>();
        services.AddScoped<IContactMessageRepository, ContactMessageRepository>();
        services.AddScoped<ILeadRepository, LeadRepository>();
        services.AddScoped<IOfferRepository, OfferRepository>();
        services.AddScoped<ISurveyResponseRepository, SurveyResponseRepository>();
        services.AddScoped<IMarketingEventRepository, MarketingEventRepository>();
        services.AddScoped<IPropertyShareEventRepository, PropertyShareEventRepository>();
        services.AddScoped<IPropertyAttributionEventRepository, PropertyAttributionEventRepository>();
        services.AddScoped<IUserDirectoryReadService, UserDirectoryReadService>();
        services.AddScoped<IUserAccountRepository, UserAccountRepository>();
        services.AddScoped<IAccountDataExportRepository, HudhudNestApi.Infrastructure.Users.AccountDataExportRepository>();
        services.AddScoped<IMessageRepository, MessageRepository>();
        services.AddScoped<IPlanRepository, PlanRepository>();
        services.AddScoped<IPlanRequestRepository, PlanRequestRepository>();

        // HudhudNest Services Marketplace
        services.AddScoped<IServiceProviderRepository, ServiceProviderRepository>();
        services.AddScoped<IServiceOfferingRepository, ServiceOfferingRepository>();
        services.AddScoped<IServiceRequestRepository, ServiceRequestRepository>();
        services.AddScoped<IServiceRequestStatusHistoryRepository, ServiceRequestStatusHistoryRepository>();
        services.AddScoped<IServiceReviewRepository, ServiceReviewRepository>();
        services.AddScoped<IServiceReviewReportRepository, ServiceReviewReportRepository>();
        services.AddScoped<IServiceRequestAdminRepository, ServiceRequestAdminRepository>();
        services.AddScoped<IServiceRequestDocumentRepository, ServiceRequestDocumentRepository>();
        services.AddScoped<IServiceRequestMessageRepository, ServiceRequestMessageRepository>();
        services.AddHostedService<ServiceRequestLifecycleHostedService>();

        // Public leads (buy/rent requests without an account) and the footer social links.
        services.AddOptions<HudhudNestApi.Application.Leads.LeadOptions>()
            .Bind(configuration.GetSection(HudhudNestApi.Application.Leads.LeadOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<HudhudNestApi.Application.Leads.LeadOptions>, HudhudNestApi.Application.Leads.LeadOptionsValidator>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<HudhudNestApi.Application.Leads.ILeadRepository, HudhudNestApi.Infrastructure.Leads.LeadRepository>();
        services.AddScoped<HudhudNestApi.Application.Leads.ILeadReader, HudhudNestApi.Infrastructure.Leads.LeadReader>();
        services.AddScoped<HudhudNestApi.Application.Leads.ILeadOfficeMatcher, HudhudNestApi.Infrastructure.Leads.LeadOfficeMatcher>();
        services.AddSingleton<HudhudNestApi.Application.Leads.ILeadClientKey, HudhudNestApi.Infrastructure.Leads.LeadClientKey>();
        services.AddHttpClient<HudhudNestApi.Application.Leads.ILeadChallengeVerifier, HudhudNestApi.Infrastructure.Leads.TurnstileLeadChallengeVerifier>(c => c.Timeout = TimeSpan.FromSeconds(5));
        services.AddScoped<HudhudNestApi.Application.Site.ISocialLinkRepository, HudhudNestApi.Infrastructure.Site.SocialLinkRepository>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Leads.LeadNotificationSweepHostedService>();
        services.AddHostedService<HudhudNestApi.Infrastructure.Leads.LeadEscalationHostedService>();
        services.AddSingleton<HudhudNestApi.Application.Leads.ILeadChannelProbe, HudhudNestApi.Infrastructure.Leads.LeadChannelProbe>();
        services.AddScoped<HudhudNestApi.Application.Leads.ILeadCustomerNotifier, HudhudNestApi.Infrastructure.Leads.LeadCustomerNotifier>();
        services.AddHostedService<ShortStayBookingLifecycleHostedService>();
        services.AddScoped<IServiceRequestNumberGenerator, ServiceRequestNumberGenerator>();
        services.AddScoped<IServiceProviderApplicationRepository, ServiceProviderApplicationRepository>();
        services.AddScoped<IServiceProviderEventRepository, ServiceProviderEventRepository>();
        services.AddScoped<HudhudNestApi.Application.Moderation.IListingReportRepository, HudhudNestApi.Infrastructure.Moderation.ListingReportRepository>();
        services.AddOptions<HudhudNestApi.Application.Moderation.ListingReportOptions>()
            .Bind(configuration.GetSection(HudhudNestApi.Application.Moderation.ListingReportOptions.SectionName));
        services.AddScoped<IGovernorateLookup, GovernorateLookup>();

        // Smart home carousel (listings matched to the visitor's area + admin campaign cards).
        services.AddScoped<HudhudNestApi.Application.Marketing.HomeCards.IHomeCardRepository, HudhudNestApi.Infrastructure.Marketing.HomeCardRepository>();
        services.AddScoped<HudhudNestApi.Application.Marketing.HomeCards.IHomeCardCandidateReader, HudhudNestApi.Infrastructure.Marketing.HomeCardCandidateReader>();
        services.AddScoped<HudhudNestApi.Application.Marketing.HomeCards.IHomeCardsCache, HudhudNestApi.Infrastructure.Marketing.HomeCardsCache>();
        services.AddOptions<HudhudNestApi.Application.Marketing.HomeCards.HomeCardsOptions>()
            .Bind(configuration.GetSection(HudhudNestApi.Application.Marketing.HomeCards.HomeCardsOptions.SectionName));

        // Short-Stay Accommodation subsystem
        services.AddScoped<IAccommodationTypeRepository, AccommodationTypeRepository>();
        services.AddScoped<IShortStayListingRepository, ShortStayListingRepository>();
        services.AddScoped<IShortStayLocationResolver, ShortStayLocationResolver>();
        services.AddScoped<IRoomTypeRepository, RoomTypeRepository>();
        services.AddScoped<IAccommodationUnitRepository, AccommodationUnitRepository>();
        services.AddScoped<IPricingRuleRepository, PricingRuleRepository>();
        services.AddScoped<IMinimumStayRuleRepository, MinimumStayRuleRepository>();
        services.AddScoped<IBookingRepository, BookingRepository>();
        services.AddScoped<IBookingMessageRepository, BookingMessageRepository>();
        services.AddScoped<IShortStayReviewRepository, ShortStayReviewRepository>();
        services.AddScoped<IPricingCalculationService, PricingCalculationService>();
        services.AddScoped<IReviewTargetPolicy, ReviewTargetPolicy>();

        // App Update Management (Phase 1)
        services.AddScoped<IAppReleaseRepository, AppReleaseRepository>();
        services.AddScoped<IAppReleaseCacheService, CachedAppReleaseCacheService>();

        // Investment Discovery module (Phase 1)
        services.AddScoped<IInvestmentProjectRepository, InvestmentProjectRepository>();
        services.AddScoped<IInvestmentProjectFinancialsRepository, InvestmentProjectFinancialsRepository>();
        services.AddScoped<IInvestmentRiskAssessmentRepository, InvestmentRiskAssessmentRepository>();
        services.AddScoped<IInvestmentDocumentRepository, InvestmentDocumentRepository>();
        services.AddScoped<IInvestmentUpdateRepository, InvestmentUpdateRepository>();
        services.AddScoped<IInvestmentWatchlistRepository, InvestmentWatchlistRepository>();
        services.AddScoped<IInvestmentInterestRepository, InvestmentInterestRepository>();
        services.AddHostedService<InvestmentScheduledPublishHostedService>();

        // Valuation module (Stage 5 — 24h SLA enforcement; Stage 6 — office dashboard/response)
        services.AddScoped<IValuationInquiryRepository, ValuationInquiryRepository>();
        services.AddScoped<IValuationOfficeInvitationRepository, ValuationOfficeInvitationRepository>();
        services.AddScoped<IValuationOfficeResponseRepository, ValuationOfficeResponseRepository>();
        services.AddScoped<IValuationContactConsentRepository, ValuationContactConsentRepository>();
        services.AddHostedService<ValuationInquiryExpiryHostedService>();

        return services;
    }
}
