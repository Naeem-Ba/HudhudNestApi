using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Behaviors;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Services;
using HudhudNestApi.Application.Admin.Interfaces;
using HudhudNestApi.Application.Admin.Services;
using HudhudNestApi.Application.Auth.Commands.SocialLogin;
using HudhudNestApi.Application.Auth.Commands.RefreshToken;
using HudhudNestApi.Application.Auth.Abstractions;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Orchestration;
using HudhudNestApi.Application.Auth.Policies;
using HudhudNestApi.Application.Auth.Services;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Listings.Services;
using HudhudNestApi.Application.SocialDistribution.Services;
using HudhudNestApi.Application.Valuation.Interfaces;
using HudhudNestApi.Application.Valuation.Services;

namespace HudhudNestApi.Application;

/// <summary>
/// Extension method to register all Application layer services.
/// Call: builder.Services.AddApplication()
///
/// NEW FILE - was completely missing.
/// Without this, MediatR, validators, and pipeline behaviors are never registered,
/// so ALL Commands/Queries silently fail at runtime.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        // MediatR
        // Scans this assembly for all IRequestHandler<,> implementations
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);

            // Pipeline order: Telemetry -> Logging -> Validation -> Handler
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(TelemetryBehavior<,>));
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        });

        // FluentValidation
        // Scans for all AbstractValidator<T> in this assembly
        services.AddValidatorsFromAssembly(assembly);
        services.AddScoped<RefreshTokenReuseHandler>();
        services.AddScoped<Services.ProviderOnboarding.ProviderAdminDetailBuilder>();
        services.AddScoped<Services.ProviderOnboarding.ServiceProviderApproval>();
        // Listing reports (moderation): the notifier and the admin detail view are shared by several handlers.
        services.AddScoped<Moderation.ListingReportNotifier>();
        services.AddScoped<Investments.Services.InvestmentInterestNotifier>();
        services.AddScoped<Investments.Services.AgencyInvestmentAccess>();
        services.AddScoped<Investments.Services.InvestmentOfficeNotifier>();
        services.AddScoped<Agencies.Founding.FoundingOfficeNotifier>();
        services.AddScoped<Leads.LeadDistributionService>();
        services.AddScoped<Leads.LeadNotificationDispatcher>();
        services.AddScoped<Leads.LeadEscalationService>();
        services.AddScoped<Leads.LeadLifecycleService>();
        services.AddSingleton<Leads.LeadWorkingCalendar>();
        services.AddSingleton<Leads.LeadTrackingCodes>();
        services.AddScoped<Leads.LeadOfficeResolver>();
        services.AddScoped<Investments.Services.InvestmentWatcherNotifier>();
        services.AddScoped<Contact.Services.ContactMessageNotifier>();
        services.AddScoped<Plans.Services.BillingNotifier>();
        services.AddScoped<Listings.ExtraListing.ExtraListingService>();
        services.AddScoped<Admin.Services.AdminExtraListingService>();
        services.AddScoped<Moderation.ListingReportAdminDetailBuilder>();
        services.AddScoped<Moderation.ListingReportTransitions>();

        // Electronic payments. Switched OFF by default (Payments:Enabled=false); providers are registered by Infrastructure.
        services.AddScoped<Payments.Services.PaymentAuditWriter>();
        services.AddScoped<Payments.Services.IPaymentOptionsAccessor, Payments.Services.PaymentOptionsAccessor>();
        services.AddScoped<Newsletter.INewsletterSubscriptionService, Newsletter.NewsletterSubscriptionService>();
        services.AddScoped<Payments.Services.IPaymentPricingService, Payments.Services.PaymentPricingService>();
        services.AddScoped<Payments.Services.IPaymentProviderCatalog, Payments.Services.PaymentProviderCatalog>();
        services.AddScoped<Payments.Services.IPaymentOrderService, Payments.Services.PaymentOrderService>();
        services.AddScoped<Payments.Services.IPaymentInvoiceService, Payments.Services.PaymentInvoiceService>();
        services.AddScoped<Payments.Services.IPaymentSettlementService, Payments.Services.PaymentSettlementService>();
        services.AddScoped<Payments.Services.IPaymentFulfilmentService, Payments.Services.PaymentFulfilmentService>();
        services.AddScoped<Payments.Services.PaymentSubscriptionService>();
        services.AddScoped<Payments.Services.IPaymentSubscriptionEngine>(sp => sp.GetRequiredService<Payments.Services.PaymentSubscriptionService>());
        services.AddScoped<Payments.Services.IPaymentSubscriptionService>(sp => sp.GetRequiredService<Payments.Services.PaymentSubscriptionService>());
        services.AddScoped<Payments.Services.IPaymentRefundService, Payments.Services.PaymentRefundService>();
        services.AddScoped<Payments.Services.IPaymentWebhookProcessor, Payments.Services.PaymentWebhookProcessor>();
        services.AddScoped<Payments.Services.IPaymentLifecycleService, Payments.Services.PaymentLifecycleService>();
        services.AddScoped<Payments.Services.IPaymentAdminService, Payments.Services.PaymentAdminService>();
        services.AddOptions<Payments.PaymentOptions>();
        // Bound to the "ListingReports" section in AddRepositoryInfrastructure; the defaults apply without it.
        services.AddOptions<Moderation.ListingReportOptions>();
        services.AddOptions<Marketing.HomeCards.HomeCardsOptions>();
        services.AddScoped<Marketing.HomeCards.HomeInterestResolver>();
        services.AddScoped<Marketing.HomeCards.IHomeCardAutoTranslator, Marketing.HomeCards.HomeCardAutoTranslator>();
        services.AddScoped<IAuthenticationSessionIssuer, AuthenticationSessionIssuer>();
        services.AddScoped<SocialIdentityValidator>();
        services.AddScoped<SocialAccountResolver>();
        services.AddScoped<SocialAccountMutationCoordinator>();
        services.AddScoped<ISocialAuthenticationOrchestrator, SocialAuthenticationOrchestrator>();
        services.AddSingleton<SocialAccountLinkingPolicy>();
        services.AddSingleton<SocialAccountCreationPolicy>();
        services.AddSingleton<PhoneOwnershipPolicy>();
        services.AddSingleton<IPhoneVerificationPolicy, PhoneVerificationPolicy>();
        services.AddScoped<IAdminService, AdminService>();
        services.AddScoped<IAdminSubscriptionService, AdminSubscriptionService>();
        services.AddScoped<IAdminListingService, AdminListingService>();
        services.AddScoped<IAdminPaymentRequestService, AdminPaymentRequestService>();
        services.AddScoped<IAdminValuationInquiryService, AdminValuationInquiryService>();
        services.AddScoped<IPropertyOwnershipService, PropertyOwnershipService>();
        services.AddScoped<Listings.Translations.IListingTranslationService, Listings.Translations.ListingTranslationService>();
        services.AddScoped<IListingQuotaGuard, ListingQuotaGuard>();
        services.AddScoped<Bookings.Interfaces.IListingVisitCleanup, Bookings.Services.ListingVisitCleanup>();

        // Agency eligibility (verified account + paid plan) — a plain policy service asked by
        // three different agency handlers, so it is registered explicitly here rather than
        // scanned as a MediatR handler (mirrors IPropertyOwnershipService above).
        services.AddScoped<Agencies.Interfaces.IAgencyEligibilityPolicy, Agencies.Services.AgencyEligibilityPolicy>();

        // Media storage folder layout (Cloudinary today) — deterministic/pure (no I/O), so a
        // singleton is safe, same reasoning as PwnedPasswordsCircuitBreaker below. Every upload
        // handler asks this for the folder instead of hardcoding one, so the storage layout is
        // defined in exactly one place.
        services.AddSingleton<IMediaFolderBuilder, MediaFolderBuilder>();

        // Valuation Stage 4 (Office Matching) — a plain orchestration service, not a
        // MediatR handler, so it needs an explicit registration here rather than assembly
        // scanning (mirrors IPropertyOwnershipService above).
        services.AddScoped<IOfficeMatchingService, OfficeMatchingService>();

        // Valuation Stage 5 (24h SLA enforcement) — same reasoning as IOfficeMatchingService
        // above: a plain orchestration service invoked from ValuationInquiryExpiryHostedService's
        // scoped work, not a MediatR handler.
        services.AddScoped<IValuationSlaEnforcementService, ValuationSlaEnforcementService>();

        // Provinces & Distribution Rules (Phase 4) — a plain orchestration service, not a
        // MediatR handler, so it needs an explicit registration here rather than assembly
        // scanning (mirrors IPropertyOwnershipService above).
        services.AddScoped<IDistributionEngine, DistributionEngine>();

        // AI Social Content (Phase 8) — TemplateSocialContentGenerator is deterministic/pure
        // (no I/O), so a Singleton is safe and avoids a per-request allocation; see
        // ISocialContentGenerator's docs for how a future real AI-backed implementation replaces
        // this registration alone, with no other code changed.
        services.AddSingleton<SocialDistribution.AiContent.ISocialContentGenerator, SocialDistribution.AiContent.TemplateSocialContentGenerator>();

        // Password security service.
        // Validates password complexity, rejects common patterns locally, and screens
        // against Have I Been Pwned.
        //
        // The breaker is a singleton on purpose: it counts consecutive failures across
        // requests, which a scoped instance could never see.
        services.AddSingleton<PwnedPasswordsCircuitBreaker>();

        // Was `new HttpClient(...)` inside a scoped factory: one client per request
        // scope, never disposed, so sockets accumulated in TIME_WAIT and DNS changes
        // were never picked up. AddHttpClient pools the handler -- the same pattern
        // already used for AppleTokenVerifier, HttpSmsService and Cloudinary.
        services.AddHttpClient<IPasswordSecurityService, PasswordSecurityService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(5);
            client.DefaultRequestHeaders.Add("User-Agent", "HudhudNestApi-PasswordValidator/1.0");
        });

        return services;
    }
}

