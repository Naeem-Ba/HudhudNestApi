using HudhudNestApi.Application.Administration;
using HudhudNestApi.Security.RegionalAdministration;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Agencies.Founding;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Founding Offices administration: statistics, the governorate distribution, the offices, the history and the
/// advisory governorate targets, plus granting and withdrawing the badge. Admin-only on the class, so every action is
/// authorised on the server; the acting admin always comes from the token, never from a body. Nothing here is public.
/// </summary>
[ApiController]
[Route("api/admin/founding-offices")]
[Authorize(Roles = RoleNames.Admin)]
public sealed class AdminFoundingOfficesController : ControllerBase
{
    private readonly ISender _mediator;

    public AdminFoundingOfficesController(ISender mediator) => _mediator = mediator;

    [HttpGet("statistics")]
    [ProducesResponseType(typeof(FoundingOfficeStatisticsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Statistics(CancellationToken ct)
        => Ok(await _mediator.Send(new GetFoundingOfficeStatisticsQuery(), ct));

    /// <summary>Every governorate (zeros included). sortBy: count, name, granted, revoked, remaining.</summary>
    [HttpGet("provinces")]
    [ProducesResponseType(typeof(IReadOnlyList<FoundingOfficeProvinceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Provinces(
        [FromQuery] string? search, [FromQuery] string sortBy = "count", [FromQuery] bool descending = true, CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetFoundingOfficesByProvinceQuery(search, sortBy, descending), ct));

    [HttpGet("provinces/{governorateId:int}")]
    [ProducesResponseType(typeof(FoundingOfficeProvinceDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ProvinceDetail(int governorateId, CancellationToken ct)
        => Ok(await _mediator.Send(new GetFoundingOfficeProvinceDetailQuery(governorateId), ct));

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<FoundingOfficeListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] int? governorateId,
        [FromQuery] bool unclassified = false,
        [FromQuery] int? districtId = null,
        [FromQuery] FoundingOfficeBadgeStatus? status = null,
        [FromQuery] FoundingOfficeSort sort = FoundingOfficeSort.GrantedAtDesc,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetFoundingOfficesQuery(
            new FoundingOfficeFilter(search, governorateId, unclassified, districtId, status, sort, page, pageSize)), ct));

    [HttpGet("history")]
    [ProducesResponseType(typeof(PagedResult<FoundingOfficeHistoryItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> History(
        [FromQuery] Guid? agencyId, [FromQuery] FoundingOfficeEventType? type, [FromQuery] int? governorateId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetFoundingOfficeHistoryQuery(
            new FoundingOfficeHistoryFilter(agencyId, type, governorateId, page, pageSize)), ct));

    [HttpGet("agencies/{agencyId:guid}/history")]
    [ProducesResponseType(typeof(PagedResult<FoundingOfficeHistoryItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> AgencyHistory(Guid agencyId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetFoundingOfficeHistoryQuery(
            new FoundingOfficeHistoryFilter(agencyId, null, null, page, pageSize)), ct));

    [HttpGet("agencies/{agencyId:guid}/eligibility")]
    [ProducesResponseType(typeof(FoundingOfficeEligibilityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Eligibility(Guid agencyId, CancellationToken ct)
        => Ok(await _mediator.Send(new GetFoundingOfficeEligibilityQuery(agencyId), ct));

    [HttpPost("agencies/{agencyId:guid}/grant")]
    [RefusesConflict(CentralSubject.Agency, "agencyId")]
    [ProducesResponseType(typeof(FoundingOfficeChangeResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Grant(Guid agencyId, CancellationToken ct)
        => Ok(await _mediator.Send(new GrantFoundingOfficeCommand(agencyId, AdminId(), ClientIp()), ct));

    [HttpPost("agencies/{agencyId:guid}/revoke")]
    [RefusesConflict(CentralSubject.Agency, "agencyId")]
    [ProducesResponseType(typeof(FoundingOfficeChangeResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revoke(Guid agencyId, [FromBody] RevokeBody body, CancellationToken ct)
        => Ok(await _mediator.Send(new RevokeFoundingOfficeCommand(agencyId, body.Reason ?? string.Empty, AdminId(), ClientIp()), ct));

    [HttpGet("targets")]
    [ProducesResponseType(typeof(IReadOnlyList<FoundingOfficeProvinceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Targets([FromQuery] bool onlyWithTarget = false, CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetFoundingOfficeRegionalTargetsQuery(onlyWithTarget), ct));

    /// <summary>Sets or changes a governorate's advisory target. It never limits a grant.</summary>
    [HttpPut("provinces/{governorateId:int}/target")]
    [ProducesResponseType(typeof(FoundingOfficeProvinceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetTarget(int governorateId, [FromBody] TargetBody body, CancellationToken ct)
        => Ok(await _mediator.Send(new UpdateFoundingOfficeRegionalTargetCommand(governorateId, body.TargetCount, AdminId(), ClientIp()), ct));

    [HttpDelete("provinces/{governorateId:int}/target")]
    [ProducesResponseType(typeof(FoundingOfficeProvinceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CancelTarget(int governorateId, CancellationToken ct)
        => Ok(await _mediator.Send(new UpdateFoundingOfficeRegionalTargetCommand(governorateId, null, AdminId(), ClientIp()), ct));

    private Guid AdminId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id)
            ? id
            : throw new UnauthorizedAccessException("Missing or invalid authenticated user id claim.");
    }

    private string? ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();

    public sealed record RevokeBody(string? Reason);

    public sealed record TargetBody(int? TargetCount);
}
