using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Security.RegionalAdministration;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Central administration of the governorates (regional administration P1): assignments, what no governorate handles,
/// jurisdiction, reversals and the full decision log. A verified second factor is required here whatever
/// Security:AdminMfa:Mode says, because these actions hand out power.
/// </summary>
[ApiController]
[Route("api/admin/regional")]
[Authorize(Roles = RoleNames.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminRegionalController : RegionalControllerBase
{
    private readonly IRegionalReader _reader;
    private readonly IAdministrativeAssignmentService _assignments;

    public AdminRegionalController(IRegionalReader reader, IAdministrativeAssignmentService assignments, IAdministrativeDecisionEngine engine)
        : base(engine)
    {
        _reader = reader;
        _assignments = assignments;
    }

    [HttpGet("overview"), RegionalPermission(AdminPermissions.AssignmentsView)]
    public async Task<ActionResult<IReadOnlyList<GovernorateOverviewDto>>> Overview(CancellationToken ct) =>
        Ok(await _reader.GetOverviewAsync(HttpContext.CentralScope(), ct));

    // ── Assignments ──────────────────────────────────────────────────────

    [HttpGet("assignments"), RegionalPermission(AdminPermissions.AssignmentsView)]
    public async Task<ActionResult<RegionalPage<AssignmentDto>>> Assignments(
        [FromQuery] int? governorateId, [FromQuery] AdministrativeAssignmentStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListAssignmentsAsync(HttpContext.CentralScope(), governorateId, status, RegionalPaging.Of(page, pageSize), ct));

    [HttpGet("assignments/candidate"), RegionalPermission(AdminPermissions.AssignmentsView)]
    public async Task<ActionResult<AssignmentCandidateDto>> Candidate([FromQuery] Guid userId, [FromQuery] int governorateId, CancellationToken ct) =>
        Ok(await _assignments.InspectCandidateAsync(userId, governorateId, ct));

    [HttpPost("assignments"), RegionalPermission(AdminPermissions.AssignmentsManage)]
    public async Task<ActionResult<AssignmentDto>> CreateAssignment([FromBody] CreateAssignmentRequest body, CancellationToken ct)
    {
        Rules().Require(body.UserId is { } u && u != Guid.Empty, "userId", "USER_REQUIRED")
            .Require(body.GovernorateId is > 0, "governorateId", "GOVERNORATE_REQUIRED").Reason(body.Reason).ThrowIfInvalid();
        var created = await _assignments.CreateAsync(
            new(body.UserId!.Value, body.GovernorateId!.Value, body.ExpiresAt?.UtcDateTime, body.Reason!.Trim(), body.LocalInterestAcknowledged),
            HttpContext.CentralScope(), HttpContext.DecisionContext(), ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    // First activation and recovery of the second factor: two central administrators, never one.

    [HttpGet("access-requests"), RegionalPermission(AdminPermissions.AssignmentsView)]
    public async Task<ActionResult<RegionalPage<AccessRequestDto>>> AccessRequests(
        [FromQuery] bool? openOnly, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _assignments.ListAccessRequestsAsync(HttpContext.CentralScope(), openOnly ?? true, RegionalPaging.Of(page, pageSize), ct));

    [HttpPost("assignments/{id:guid}/access-requests"), RegionalPermission(AdminPermissions.AssignmentsManage)]
    public async Task<ActionResult<AccessRequestDto>> OpenAccessRequest(Guid id, [FromBody] OpenAccessRequestBody body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).Require(body.Kind is { } k && Enum.IsDefined(k), "kind", "KIND_REQUIRED")
            .Require(body.Channel is { } c && Enum.IsDefined(c), "channel", "CHANNEL_REQUIRED")
            .Evidence(body.Method, body.Reference).Reason(body.Reason).ThrowIfInvalid();
        var opened = await _assignments.OpenAccessRequestAsync(new(id, body.ExpectedVersion!.Value, body.Kind!.Value, body.Channel!.Value,
            new(body.Method!.Value, body.Reference!.Trim()), body.ReplacesAssignmentId, body.Reason!.Trim()),
            HttpContext.CentralScope(), HttpContext.DecisionContext(), ct);
        return StatusCode(StatusCodes.Status201Created, opened);
    }

    [HttpPost("access-requests/{id:guid}/approve"), RegionalPermission(AdminPermissions.AssignmentsManage)]
    public async Task<ActionResult<ApprovedAccessDto>> ApproveAccessRequest(Guid id, [FromBody] ApproveAccessRequestBody body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).Evidence(body.Method, body.Reference).Reason(body.Reason).ThrowIfInvalid();
        return Ok(await _assignments.ApproveAccessRequestAsync(
            new(id, body.ExpectedVersion!.Value, new(body.Method!.Value, body.Reference!.Trim()), body.Reason!.Trim()),
            HttpContext.CentralScope(), HttpContext.DecisionContext(), ct));
    }

    [HttpPost("access-requests/{id:guid}/cancel"), RegionalPermission(AdminPermissions.AssignmentsManage)]
    public async Task<ActionResult<AccessRequestDto>> CancelAccessRequest(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return Ok(await _assignments.CancelAccessRequestAsync(new(id, body.ExpectedVersion!.Value, body.ReasonCode!, body.Reason!.Trim()),
            HttpContext.CentralScope(), HttpContext.DecisionContext(), ct));
    }

    [HttpPost("assignments/{id:guid}/suspend"), RegionalPermission(AdminPermissions.AssignmentsManage)]
    public Task<ActionResult<AssignmentDto>> SuspendAssignment(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        ChangeAssignmentAsync(id, AssignmentTransition.Suspend, body, ct);

    [HttpPost("assignments/{id:guid}/reactivate"), RegionalPermission(AdminPermissions.AssignmentsManage)]
    public Task<ActionResult<AssignmentDto>> ReactivateAssignment(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        ChangeAssignmentAsync(id, AssignmentTransition.Reactivate, body, ct);

    [HttpPost("assignments/{id:guid}/revoke"), RegionalPermission(AdminPermissions.AssignmentsManage)]
    public Task<ActionResult<AssignmentDto>> RevokeAssignment(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct) =>
        ChangeAssignmentAsync(id, AssignmentTransition.Revoke, body, ct);

    private async Task<ActionResult<AssignmentDto>> ChangeAssignmentAsync(Guid id, AssignmentTransition transition, ReasonedCommand body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return Ok(await _assignments.ChangeAsync(new(id, body.ExpectedVersion!.Value, transition, body.ReasonCode!, body.Reason!.Trim()),
            HttpContext.CentralScope(), HttpContext.DecisionContext(), ct));
    }

    // ── What no governorate handles ──────────────────────────────────────

    [HttpGet("queues/central"), RegionalPermission(AdminPermissions.ListingsReview)]
    public async Task<ActionResult<RegionalPage<RegionalCaseDto>>> CentralQueue([FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListCentralQueueAsync(HttpContext.CentralScope(), RegionalPaging.Of(page, pageSize), ct));

    [HttpPost("moderation/cases/{id:guid}/decision"), RegionalPermission(AdminPermissions.ListingsReview)]
    public Task<ActionResult<DecisionResultDto>> DecideCase(Guid id, [FromBody] CaseDecisionRequest body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).Require(body.Outcome is { } o && Enum.IsDefined(o), "outcome", "OUTCOME_REQUIRED")
            .ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return DecideAsync(new DecideCaseCommand(id, body.ExpectedVersion, body.Outcome!.Value, body.ReasonCode!, body.Reason!.Trim()), ct);
    }

    [HttpGet("unassigned"), RegionalPermission(AdminPermissions.JurisdictionChange)]
    public async Task<ActionResult<RegionalPage<UnassignedDto>>> Unassigned(
        [FromQuery] AdministrativeResourceType type, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        EnsureHasGovernorate(type);
        return Ok(await _reader.ListUnassignedAsync(HttpContext.CentralScope(), type, RegionalPaging.Of(page, pageSize), ct));
    }

    [HttpPost("unassigned/{type}/{id:guid}/classify"), RegionalPermission(AdminPermissions.JurisdictionChange)]
    public Task<ActionResult<DecisionResultDto>> Classify(AdministrativeResourceType type, Guid id, [FromBody] ClassificationRequest body, CancellationToken ct) =>
        MoveAsync(type, id, body, onlyIfUnset: true, ct);

    [HttpPost("jurisdiction/{type}/{id:guid}/relocate"), RegionalPermission(AdminPermissions.JurisdictionChange)]
    public Task<ActionResult<DecisionResultDto>> Relocate(AdministrativeResourceType type, Guid id, [FromBody] ClassificationRequest body, CancellationToken ct) =>
        MoveAsync(type, id, body, onlyIfUnset: false, ct);

    private Task<ActionResult<DecisionResultDto>> MoveAsync(
        AdministrativeResourceType type, Guid id, ClassificationRequest body, bool onlyIfUnset, CancellationToken ct)
    {
        EnsureHasGovernorate(type);
        Rules().Version(body.ExpectedVersion).Require(body.GovernorateId is > 0, "governorateId", "GOVERNORATE_REQUIRED")
            .Require(body.Evidence is { } e && Enum.IsDefined(e), "evidence", "EVIDENCE_REQUIRED")
            .ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return DecideAsync(new JurisdictionCommand(type, id, body.ExpectedVersion, body.GovernorateId!.Value, onlyIfUnset,
            body.Evidence!.Value, body.ReasonCode!, body.Reason!.Trim()), ct);
    }

    private static void EnsureHasGovernorate(AdministrativeResourceType type) => Rules()
        .Require(type is AdministrativeResourceType.Property or AdministrativeResourceType.ShortStay or AdministrativeResourceType.Agency
            or AdministrativeResourceType.ServiceProvider or AdministrativeResourceType.ProviderApplication, "type", "RESOURCE_TYPE_UNKNOWN")
        .ThrowIfInvalid();

    // ── Decisions and referrals ──────────────────────────────────────────

    [HttpGet("decisions"), RegionalPermission(AdminPermissions.DecisionsView)]
    public async Task<ActionResult<RegionalPage<DecisionDto>>> Decisions(
        [FromQuery] int? governorateId, [FromQuery] Guid? actorId, [FromQuery] string? action, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListDecisionsAsync(HttpContext.CentralScope(), DecisionRange(governorateId, actorId, action, from, to), RegionalPaging.Of(page, pageSize), ct));

    [HttpPost("decisions/{id:guid}/reverse"), RegionalPermission(AdminPermissions.DecisionsReverse)]
    public Task<ActionResult<DecisionResultDto>> Reverse(Guid id, [FromBody] ReverseDecisionRequest body, CancellationToken ct)
    {
        Rules().ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return DecideAsync(new ReverseDecisionCommand(id, body.ReasonCode!, body.Reason!.Trim()), ct);
    }

    [HttpGet("referrals"), RegionalPermission(AdminPermissions.ReferralsResolve)]
    public async Task<ActionResult<RegionalPage<ReferralDto>>> Referrals(
        [FromQuery] ConflictReferralStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListReferralsAsync(HttpContext.CentralScope(), status, RegionalPaging.Of(page, pageSize), ct));

    [HttpPost("referrals/{id:guid}/resolve"), RegionalPermission(AdminPermissions.ReferralsResolve)]
    public Task<ActionResult<DecisionResultDto>> ResolveReferral(Guid id, [FromBody] ReasonedCommand body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return DecideAsync(new ResolveReferralCommand(id, body.ExpectedVersion, body.ReasonCode!, body.Reason!.Trim()), ct);
    }

    // ── Offices, with central authority ──────────────────────────────────

    [HttpGet("agencies"), RegionalPermission(AdminPermissions.OfficesView)]
    public async Task<ActionResult<RegionalPage<RegionalAgencyDto>>> Agencies(
        [FromQuery] AgencyApprovalStatus? approval, [FromQuery] bool? suspended, [FromQuery] string? q,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        Ok(await _reader.ListAgenciesAsync(HttpContext.RegionalScope(), new(approval, suspended, q), RegionalPaging.Of(page, pageSize), ct));

    [HttpGet("agencies/{id:guid}"), RegionalPermission(AdminPermissions.OfficesView)]
    public async Task<ActionResult<RegionalAgencyDetailDto>> Agency(Guid id, CancellationToken ct) =>
        Ok(Found(await _reader.GetAgencyAsync(HttpContext.RegionalScope(), id, ct)));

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
}
