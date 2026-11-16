using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Agencies.Verification;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Admin view of real-estate offices and their administrative verification. Admin-only on the class, so
/// every action is authorized on the server; the acting admin always comes from the token.
/// </summary>
[ApiController]
[Route("api/admin/agencies")]
[Authorize(Roles = RoleNames.Admin)]
public sealed class AdminAgenciesController : ControllerBase
{
    private readonly ISender _mediator;

    public AdminAgenciesController(ISender mediator) => _mediator = mediator;

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AdminAgencySummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(
        [FromQuery] string? search,
        [FromQuery] AgencyVerificationStatus? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(await _mediator.Send(new SearchAgenciesForAdminQuery(
            new AdminAgencyFilter(search, status, page, pageSize)), ct));

    [HttpGet("{id:guid}/verification-history")]
    [ProducesResponseType(typeof(IReadOnlyList<AgencyVerificationEventDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetVerificationHistory(Guid id, CancellationToken ct)
        => Ok(await _mediator.Send(new GetAgencyVerificationHistoryQuery(id), ct));

    [HttpPut("{id:guid}/verification")]
    [ProducesResponseType(typeof(AdminAgencySummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetVerification(Guid id, [FromBody] SetVerificationBody body, CancellationToken ct)
        => Ok(await _mediator.Send(new SetAgencyVerificationCommand(
            id, body.Status, body.Reason ?? string.Empty, AdminId(), ClientIp()), ct));

    private Guid AdminId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id)
            ? id
            : throw new UnauthorizedAccessException("Missing or invalid authenticated user id claim.");
    }

    private string? ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();

    public sealed record SetVerificationBody(AgencyVerificationStatus Status, string? Reason);
}
