using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Compliance;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Legal holds (admin only): while a hold is active, the account's scheduled erasure does not execute. Holds are
/// placed and released, never deleted; both actions are written to the audit log.
/// </summary>
[ApiController]
[Route("api/admin/legal-holds")]
[Authorize(Roles = RoleNames.Admin)]
public sealed class AdminLegalHoldsController : ControllerBase
{
    private readonly ISender _sender;

    public AdminLegalHoldsController(ISender sender) => _sender = sender;

    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] Guid? userAccountId, [FromQuery] bool activeOnly = true, CancellationToken ct = default)
        => Ok(await _sender.Send(new GetLegalHoldsQuery(userAccountId, activeOnly), ct));

    [HttpPost]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Place([FromBody] PlaceLegalHoldRequest dto, CancellationToken ct)
    {
        if (!TryGetAdminId(out var adminId))
            return Unauthorized();
        return Ok(await _sender.Send(new PlaceLegalHoldCommand(dto.UserAccountId, dto.Reason, adminId), ct));
    }

    [HttpPost("{id:guid}/release")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Release(Guid id, CancellationToken ct)
    {
        if (!TryGetAdminId(out var adminId))
            return Unauthorized();
        var result = await _sender.Send(new ReleaseLegalHoldCommand(id, adminId), ct);
        return result is null ? NotFound() : Ok(result);
    }

    private bool TryGetAdminId(out Guid adminId)
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out adminId);
}

public sealed record PlaceLegalHoldRequest(Guid UserAccountId, string Reason);
