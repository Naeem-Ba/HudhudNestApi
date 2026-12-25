using HudhudNestApi.Application.Administration;
using HudhudNestApi.Security.RegionalAdministration;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Administration of public leads: the full list, one lead with the offices that got it and how each handled it, statistics,
/// redistribution, and the per-office stop switch. Admin-only on the class; the acting admin always comes from the token.
/// Offices' private notes are not part of any response here.
/// </summary>
[ApiController]
[Route("api/admin/leads")]
[Authorize(Roles = RoleNames.Admin)]
public sealed class AdminLeadsController : ControllerBase
{
    private readonly ISender _sender;

    public AdminLeadsController(ISender sender) => _sender = sender;

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AdminLeadListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] string? reference, [FromQuery] LeadKind? kind, [FromQuery] LeadStatus? status, [FromQuery] int? governorateId,
        [FromQuery] int? districtId, [FromQuery] int? neighborhoodId, [FromQuery] bool? accountOnly, [FromQuery] bool unhandled = false,
        [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(await _sender.Send(new GetAdminLeadsQuery(new AdminLeadFilter(
            reference, kind, status, governorateId, districtId, neighborhoodId, accountOnly, unhandled, Utc(from), Utc(to), page, pageSize)), ct));

    [HttpGet("stats")]
    [ProducesResponseType(typeof(AdminLeadStatsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Stats([FromQuery] int days = 30, CancellationToken ct = default)
        => Ok(await _sender.Send(new GetAdminLeadStatsQuery(days), ct));

    /// <summary>Lifecycle metrics by kind, governorate and office for the last <c>days</c> days (1 to 365). Aggregates only.</summary>
    [HttpGet("metrics")]
    [ProducesResponseType(typeof(AdminLeadMetricsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Metrics([FromQuery] int days = 30, CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _sender.Send(new GetAdminLeadMetricsQuery(days), ct));
    }

    /// <summary>Read-only check of the notice channels (push, e-mail, tracking key, unsent notices). Booleans and counts only, never a secret.</summary>
    [HttpGet("channels")]
    [ProducesResponseType(typeof(LeadChannelStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Channels(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _sender.Send(new GetLeadChannelStatusQuery(), ct));
    }

    [HttpGet("offices")]
    [ProducesResponseType(typeof(PagedResult<AdminOfficeLeadPerformanceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Offices(
        [FromQuery] string? search, [FromQuery] bool blockedOnly = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await _sender.Send(new GetAdminLeadOfficesQuery(search, blockedOnly, page, pageSize), ct));

    [HttpGet("{leadId:guid}")]
    [ProducesResponseType(typeof(AdminLeadDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Detail(Guid leadId, CancellationToken ct)
        => Ok(await _sender.Send(new GetAdminLeadQuery(leadId), ct));

    [HttpPost("{leadId:guid}/redistribute")]
    [RefusesConflict(CentralSubject.PublicLead, "leadId")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(RedistributeLeadResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Redistribute(
        Guid leadId, [FromBody] RedistributeLeadRequest? body, [FromServices] IAdministrativeDecisionEngine decisions, CancellationToken ct)
    {
        // Naming the office that gets the request is a decision about that office as well.
        foreach (var agencyId in body?.AgencyIds?.Distinct() ?? [])
            await decisions.EnsureNoConflictAsync(CentralSubject.Agency, agencyId, "AdminLeads.Redistribute", AdminId(), ownRightAllowed: false, ct);
        return Ok(await _sender.Send(new RedistributeLeadCommand(leadId, body?.AgencyIds, body?.ExtraCount, AdminId(), Ip()), ct));
    }

    /// <summary>Closes a request on behalf of the customer or after an investigation. A reason of 10 to 500 characters is mandatory and kept in the history.</summary>
    [HttpPost("{leadId:guid}/close")]
    [RefusesConflict(CentralSubject.PublicLead, "leadId")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AdminLeadStateResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Close(Guid leadId, [FromBody] AdminLeadReasonRequest? body, CancellationToken ct)
        => Ok(await _sender.Send(new CloseLeadByAdminCommand(leadId, body?.Reason, AdminId(), Ip()), ct));

    /// <summary>Reopens a closed request without creating a second assignment. A reason is mandatory.</summary>
    [HttpPost("{leadId:guid}/reopen")]
    [RefusesConflict(CentralSubject.PublicLead, "leadId")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AdminLeadStateResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reopen(Guid leadId, [FromBody] AdminLeadReasonRequest? body, CancellationToken ct)
        => Ok(await _sender.Send(new ReopenLeadByAdminCommand(leadId, body?.Reason, AdminId(), Ip()), ct));

    /// <summary>Withdraws the optional marketing consent of one request; the request itself stays. 204 even when there was nothing to withdraw.</summary>
    [HttpPost("{leadId:guid}/withdraw-marketing")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> WithdrawMarketing(Guid leadId, CancellationToken ct)
    {
        await _sender.Send(new WithdrawLeadMarketingConsentCommand(leadId, AdminId(), Ip()), ct);
        return NoContent();
    }

    public sealed record BlockBody(string? Reason);

    [HttpPost("offices/{agencyId:guid}/block")]
    [RefusesConflict(CentralSubject.Agency, "agencyId")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Block(Guid agencyId, [FromBody] BlockBody body, CancellationToken ct)
    {
        await _sender.Send(new BlockOfficeLeadsCommand(agencyId, body?.Reason, AdminId(), Ip()), ct);
        return NoContent();
    }

    [HttpPost("offices/{agencyId:guid}/unblock")]
    [RefusesConflict(CentralSubject.Agency, "agencyId")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Unblock(Guid agencyId, CancellationToken ct)
    {
        await _sender.Send(new UnblockOfficeLeadsCommand(agencyId, AdminId(), Ip()), ct);
        return NoContent();
    }

    private static DateTime? Utc(DateTime? value) => value is null ? null : DateTime.SpecifyKind(value.Value.ToUniversalTime(), DateTimeKind.Utc);

    private string? Ip() => HttpContext.Connection.RemoteIpAddress?.ToString();

    private Guid AdminId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : throw new UnauthorizedAccessException();
}
