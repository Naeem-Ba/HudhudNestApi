using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Security.RegionalAdministration;

namespace HudhudNestApi.Controllers;

/// <summary>
/// The surface of a province administrator (regional administration P1). The governorate always comes from the active
/// assignment in the database: no route, query or body has a place for one. Rules live in the reader and the engine,
/// which the central surface shares.
/// </summary>
[ApiController]
[Route("api/provincial")]
[Authorize(Roles = RoleNames.ProvinceAdmin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProvincialController : RegionalControllerBase
{
    private readonly IRegionalReader _reader;

    public ProvincialController(IRegionalReader reader, IAdministrativeDecisionEngine engine) : base(engine) => _reader = reader;

    [HttpGet("me"), RegionalSelfStatus]
    public async Task<ActionResult<ProvincialMeDto>> Me(CancellationToken ct) =>
        Ok(await _reader.GetMeAsync(HttpContext.RegionalUserId(), HttpContext.MfaEvidence(), ct));

    [HttpGet("dashboard"), RegionalPermission(AdminPermissions.ListingsView)]
    public async Task<ActionResult<RegionalDashboardDto>> Dashboard(CancellationToken ct) =>
        Ok(await _reader.GetDashboardAsync(HttpContext.ProvincialScope(), ct));

    // ── Reading ──────────────────────────────────────────────────────────

    [HttpGet("moderation/cases"), RegionalPermission(AdminPermissions.ListingsView)]
    public async Task<ActionResult<RegionalPage<RegionalCaseDto>>> Cases(
        [FromQuery] ModerationCaseStatus? status, [FromQuery] ModerationRiskTier? tier, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListCasesAsync(HttpContext.RegionalScope(), new(status, tier), RegionalPaging.Of(page, pageSize), ct));

    [HttpGet("moderation/cases/{id:guid}"), RegionalPermission(AdminPermissions.ListingsView)]
    public async Task<ActionResult<RegionalCaseDto>> Case(Guid id, CancellationToken ct) =>
        Ok(Found(await _reader.GetCaseAsync(HttpContext.RegionalScope(), id, ct)));

    [HttpGet("listings"), RegionalPermission(AdminPermissions.ListingsView)]
    public async Task<ActionResult<RegionalPage<RegionalListingDto>>> Listings(
        [FromQuery] string? kind, [FromQuery] bool? published, [FromQuery] bool? restricted, [FromQuery] string? q,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListListingsAsync(HttpContext.RegionalScope(), new(ListingKind(kind ?? "property"), published, restricted, q),
            RegionalPaging.Of(page, pageSize), ct));

    [HttpGet("listings/{kind}/{id:guid}"), RegionalPermission(AdminPermissions.ListingsView)]
    public async Task<ActionResult<RegionalListingDetailDto>> Listing(string kind, Guid id, CancellationToken ct) =>
        Ok(Found(await _reader.GetListingAsync(HttpContext.RegionalScope(), ListingKind(kind), id, ct)));

    [HttpGet("agencies"), RegionalPermission(AdminPermissions.OfficesView)]
    public async Task<ActionResult<RegionalPage<RegionalAgencyDto>>> Agencies(
        [FromQuery] AgencyApprovalStatus? approval, [FromQuery] bool? suspended, [FromQuery] string? q,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListAgenciesAsync(HttpContext.RegionalScope(), new(approval, suspended, q), RegionalPaging.Of(page, pageSize), ct));

    [HttpGet("agencies/{id:guid}"), RegionalPermission(AdminPermissions.OfficesView)]
    public async Task<ActionResult<RegionalAgencyDetailDto>> Agency(Guid id, CancellationToken ct) =>
        Ok(Found(await _reader.GetAgencyAsync(HttpContext.RegionalScope(), id, ct)));

    [HttpGet("service-providers"), RegionalPermission(AdminPermissions.ProvidersView)]
    public async Task<ActionResult<RegionalPage<RegionalProviderDto>>> Providers(
        [FromQuery] ServiceProviderStatus? status, [FromQuery] string? q, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListProvidersAsync(HttpContext.RegionalScope(), new(status, q), RegionalPaging.Of(page, pageSize), ct));

    [HttpGet("service-providers/{id:guid}"), RegionalPermission(AdminPermissions.ProvidersView)]
    public async Task<ActionResult<RegionalProviderDetailDto>> Provider(Guid id, CancellationToken ct) =>
        Ok(Found(await _reader.GetProviderAsync(HttpContext.RegionalScope(), id, ct)));

    [HttpGet("provider-applications"), RegionalPermission(AdminPermissions.ProvidersView)]
    public async Task<ActionResult<RegionalPage<RegionalApplicationDto>>> Applications(
        [FromQuery] ServiceProviderApplicationStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListApplicationsAsync(HttpContext.RegionalScope(), status, RegionalPaging.Of(page, pageSize), ct));

    [HttpGet("provider-applications/{id:guid}"), RegionalPermission(AdminPermissions.ProvidersView)]
    public async Task<ActionResult<RegionalApplicationDto>> ProviderApplication(Guid id, CancellationToken ct) =>
        Ok(Found(await _reader.GetApplicationAsync(HttpContext.RegionalScope(), id, ct)));

    [HttpGet("listing-reports"), RegionalPermission(AdminPermissions.ReportsView)]
    public async Task<ActionResult<RegionalPage<RegionalReportDto>>> Reports(
        [FromQuery] ListingReportStatus? status, [FromQuery] ListingReportPriority? priority, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListReportsAsync(HttpContext.RegionalScope(), new(status, priority, OpenOnly: status is null), RegionalPaging.Of(page, pageSize), ct));

    [HttpGet("listing-reports/{id:guid}"), RegionalPermission(AdminPermissions.ReportsView)]
    public async Task<ActionResult<RegionalReportDetailDto>> Report(Guid id, CancellationToken ct) =>
        Ok(Found(await _reader.GetReportAsync(HttpContext.RegionalScope(), id, ct)));

    [HttpGet("decisions"), RegionalPermission(AdminPermissions.DecisionsView)]
    public async Task<ActionResult<RegionalPage<DecisionDto>>> Decisions(
        [FromQuery] string? action, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListDecisionsAsync(HttpContext.RegionalScope(), DecisionRange(null, null, action, from, to), RegionalPaging.Of(page, pageSize), ct));

    // ── Listings and reports ─────────────────────────────────────────────

    [HttpPost("moderation/cases/{id:guid}/start"), RegionalPermission(AdminPermissions.ListingsReview)]
    public Task<ActionResult<DecisionResultDto>> StartCase(Guid id, [FromBody] VersionedCommand body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).ThrowIfInvalid();
        return DecideAsync(new StartCaseCommand(id, body.ExpectedVersion), ct);
    }

    [HttpPost("moderation/cases/{id:guid}/decision"), RegionalPermission(AdminPermissions.ListingsReview)]
    public Task<ActionResult<DecisionResultDto>> DecideCase(Guid id, [FromBody] CaseDecisionRequest body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).Require(body.Outcome is { } o && Enum.IsDefined(o), "outcome", "OUTCOME_REQUIRED")
            .ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return DecideAsync(new DecideCaseCommand(id, body.ExpectedVersion, body.Outcome!.Value, body.ReasonCode!, body.Reason!.Trim()), ct);
    }

    [HttpPost("listings/{kind}/{id:guid}/hide"), RegionalPermission(AdminPermissions.ListingsHide)]
    public Task<ActionResult<DecisionResultDto>> Hide(string kind, Guid id, [FromBody] HideListingRequest body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).ReasonCode(body.ReasonCode).Reason(body.Reason, RegionalCommandRules.MaxOwnerReasonLength).ThrowIfInvalid();
        return DecideAsync(new ResourceCommand(AdministrativeAction.HideListing, ListingKind(kind), id, body.ExpectedVersion,
            body.ReasonCode!, body.Reason!.Trim(), body.CaseId, body.ReportId), ct);
    }

    [HttpPost("listings/{kind}/{id:guid}/restore"), RegionalPermission(AdminPermissions.ListingsRestore)]
    public Task<ActionResult<DecisionResultDto>> Restore(string kind, Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        DecideAsync(AdministrativeAction.RestoreListing, ListingKind(kind), id, body, ct);

    [HttpPost("listing-reports/{id:guid}/actions"), RegionalPermission(AdminPermissions.ReportsDecide)]
    public Task<ActionResult<DecisionResultDto>> ActOnReport(Guid id, [FromBody] ReportActionRequest body, CancellationToken ct)
    {
        var rules = Rules().Version(body.ExpectedVersion).Require(body.Action is { } a && Enum.IsDefined(a), "action", "ACTION_REQUIRED")
            .Require(body.Action != ReportDecision.Close || (body.Outcome is { } o && Enum.IsDefined(o)), "outcome", "OUTCOME_REQUIRED");
        // Starting a review decides nothing yet, so it needs no reason; everything else does.
        if (body.Action != ReportDecision.StartReview) rules.ReasonCode(body.ReasonCode).Reason(body.Reason);
        rules.ThrowIfInvalid();
        return DecideAsync(new ReportCommand(id, body.ExpectedVersion, body.Action!.Value, body.Outcome,
            body.Action == ReportDecision.StartReview ? "REVIEW_STARTED" : body.ReasonCode!, body.Reason?.Trim()), ct);
    }

    // ── Offices and service providers ────────────────────────────────────

    [HttpPost("agencies/{id:guid}/approve"), RegionalPermission(AdminPermissions.OfficesApprove)]
    public Task<ActionResult<DecisionResultDto>> ApproveAgency(Guid id, [FromBody] VersionedCommand body, CancellationToken ct) =>
        ApproveAgencyAsync(id, body, ct);

    [HttpPost("agencies/{id:guid}/reject"), RegionalPermission(AdminPermissions.OfficesReject)]
    public Task<ActionResult<DecisionResultDto>> RejectAgency(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        DecideAsync(AdministrativeAction.RejectOffice, AdministrativeResourceType.Agency, id, body, ct);

    [HttpPost("agencies/{id:guid}/suspend"), RegionalPermission(AdminPermissions.OfficesSuspend)]
    public Task<ActionResult<DecisionResultDto>> SuspendAgency(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        DecideAsync(AdministrativeAction.SuspendOffice, AdministrativeResourceType.Agency, id, body, ct);

    [HttpPost("agencies/{id:guid}/reactivate"), RegionalPermission(AdminPermissions.OfficesReactivate)]
    public Task<ActionResult<DecisionResultDto>> ReactivateAgency(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        DecideAsync(AdministrativeAction.ReactivateOffice, AdministrativeResourceType.Agency, id, body, ct);

    [HttpPost("provider-applications/{id:guid}/approve"), RegionalPermission(AdminPermissions.ProvidersDecide)]
    public Task<ActionResult<DecisionResultDto>> ApproveApplication(Guid id, [FromBody] ProviderDecisionRequest body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion)
            .Require(body.Categories is { Count: > 0 } c && c.All(Enum.IsDefined), "categories", "CATEGORIES_REQUIRED")
            .Require(body.ServiceAreaGovernorateIds is { Count: > 0 }, "serviceAreaGovernorateIds", "SERVICE_AREA_REQUIRED").ThrowIfInvalid();
        return DecideAsync(new ApplicationCommand(id, body.ExpectedVersion, ApplicationDecision.Approve,
            body.Categories!, body.ServiceAreaGovernorateIds!, "REQUIREMENTS_MET", body.Reason?.Trim()), ct);
    }

    [HttpPost("provider-applications/{id:guid}/reject"), RegionalPermission(AdminPermissions.ProvidersDecide)]
    public Task<ActionResult<DecisionResultDto>> RejectApplication(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        DecideApplicationAsync(id, ApplicationDecision.Reject, body, ct);

    [HttpPost("provider-applications/{id:guid}/request-info"), RegionalPermission(AdminPermissions.ProvidersDecide)]
    public Task<ActionResult<DecisionResultDto>> RequestApplicationInfo(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        DecideApplicationAsync(id, ApplicationDecision.RequestInfo, body, ct);

    private Task<ActionResult<DecisionResultDto>> DecideApplicationAsync(Guid id, ApplicationDecision decision, ReasonedCommand body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return DecideAsync(new ApplicationCommand(id, body.ExpectedVersion, decision, [], [], body.ReasonCode!, body.Reason!.Trim()), ct);
    }

    [HttpPost("service-providers/{id:guid}/suspend"), RegionalPermission(AdminPermissions.ProvidersSuspend)]
    public Task<ActionResult<DecisionResultDto>> SuspendProvider(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        DecideAsync(AdministrativeAction.SuspendProvider, AdministrativeResourceType.ServiceProvider, id, body, ct);

    [HttpPost("service-providers/{id:guid}/reactivate"), RegionalPermission(AdminPermissions.ProvidersSuspend)]
    public Task<ActionResult<DecisionResultDto>> ReactivateProvider(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        DecideAsync(AdministrativeAction.ReactivateProvider, AdministrativeResourceType.ServiceProvider, id, body, ct);

    [HttpPost("service-reviews/{id:guid}/visibility"), RegionalPermission(AdminPermissions.ServicesReview)]
    public Task<ActionResult<DecisionResultDto>> ReviewVisibility(Guid id, [FromBody] ReviewVisibilityRequest body, CancellationToken ct)
    {
        Rules().Require(body.Hidden is not null, "hidden", "HIDDEN_REQUIRED").ReasonCode(body.ReasonCode)
            .Reason(body.Reason, RegionalCommandRules.MaxOwnerReasonLength).ThrowIfInvalid();
        return DecideAsync(new ReviewVisibilityCommand(id, body.Hidden!.Value, body.ReasonCode!, body.Reason!.Trim()), ct);
    }

    // ── Referral ─────────────────────────────────────────────────────────

    [HttpPost("referrals"), RegionalPermission(AdminPermissions.CasesRefer)]
    public Task<ActionResult<DecisionResultDto>> Refer([FromBody] ReferralRequest body, CancellationToken ct)
    {
        Rules().Require(body.ResourceType is AdministrativeResourceType.Property or AdministrativeResourceType.ShortStay
                or AdministrativeResourceType.Agency or AdministrativeResourceType.ServiceProvider or AdministrativeResourceType.ProviderApplication,
                "resourceType", "RESOURCE_TYPE_UNKNOWN")
            .Require(body.ResourceId is { } r && r != Guid.Empty, "resourceId", "RESOURCE_REQUIRED")
            .ReasonCode(body.ReasonCode, DecisionReasonCodes.Referral).Reason(body.Reason).ThrowIfInvalid();
        return DecideAsync(new ReferCommand(body.ResourceType!.Value, body.ResourceId!.Value, body.ReasonCode!, body.Reason!.Trim()), ct);
    }
}
