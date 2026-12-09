using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Controllers;

/// <summary>
/// The office inbox for public leads. Plain [Authorize] like the valuation inbox: the office is the one the signed-in
/// member works for, read from the account on the server, so no id supplied by the client can reach another office's
/// requests. An assignment of another office answers 404, the same as one that does not exist.
/// </summary>
[ApiController]
[Route("api/office-leads")]
[Authorize]
public sealed class OfficeLeadsController : ControllerBase
{
    private readonly ISender _sender;

    public OfficeLeadsController(ISender sender) => _sender = sender;

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<OfficeLeadListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] LeadAssignmentStatus? status, [FromQuery] LeadKind? kind, [FromQuery] int? governorateId,
        [FromQuery] int? districtId, [FromQuery] int? neighborhoodId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await _sender.Send(new GetOfficeLeadsQuery(UserId(), new OfficeLeadFilter(
            status, kind, governorateId, districtId, neighborhoodId, Utc(from), Utc(to), search, page, pageSize)), ct));

    [HttpGet("stats")]
    [ProducesResponseType(typeof(OfficeLeadStatsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Stats(CancellationToken ct)
        => Ok(await _sender.Send(new GetOfficeLeadStatsQuery(UserId()), ct));

    /// <summary>Opens one lead; the first opening marks it as viewed.</summary>
    [HttpGet("{assignmentId:guid}")]
    [ProducesResponseType(typeof(OfficeLeadDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Open(Guid assignmentId, CancellationToken ct)
        => Ok(await _sender.Send(new OpenOfficeLeadCommand(UserId(), assignmentId), ct));

    [HttpPost("{assignmentId:guid}/status")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(OfficeLeadDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeStatus(Guid assignmentId, [FromBody] ChangeLeadStatusRequest body, CancellationToken ct)
        => Ok(await _sender.Send(new ChangeOfficeLeadStatusCommand(UserId(), assignmentId, body.Status, body.Outcome ?? LeadContactOutcome.None), ct));

    [HttpPost("{assignmentId:guid}/notes")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(OfficeLeadDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AddNote(Guid assignmentId, [FromBody] AddLeadNoteRequest body, CancellationToken ct)
        => Ok(await _sender.Send(new AddOfficeLeadNoteCommand(UserId(), assignmentId, body.Text, body.Outcome ?? LeadContactOutcome.None), ct));

    [HttpGet("settings")]
    [ProducesResponseType(typeof(OfficeLeadSettingsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Settings(CancellationToken ct)
        => Ok(await _sender.Send(new GetOfficeLeadSettingsQuery(UserId()), ct));

    public sealed record PreferencesBody(bool AcceptsBuy, bool AcceptsRent, HudhudNestApi.Domain.Leads.LeadNotifyMode? NotifyMode = null);

    [HttpPut("settings")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(OfficeLeadSettingsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePreferences([FromBody] PreferencesBody body, CancellationToken ct)
        => Ok(await _sender.Send(new UpdateOfficeLeadPreferencesCommand(UserId(), body.AcceptsBuy, body.AcceptsRent, body.NotifyMode), ct));

    [HttpPost("coverage")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(CoverageAreaDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> AddCoverage([FromBody] AddCoverageAreaRequest body, CancellationToken ct)
        => StatusCode(StatusCodes.Status201Created, await _sender.Send(new AddOfficeCoverageAreaCommand(UserId(), body.GovernorateId, body.DistrictId), ct));

    [HttpDelete("coverage/{areaId:guid}")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveCoverage(Guid areaId, CancellationToken ct)
    {
        await _sender.Send(new RemoveOfficeCoverageAreaCommand(UserId(), areaId), ct);
        return NoContent();
    }

    private static DateTime? Utc(DateTime? value) => value is null ? null : DateTime.SpecifyKind(value.Value.ToUniversalTime(), DateTimeKind.Utc);

    private Guid UserId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : throw new UnauthorizedAccessException();
}
