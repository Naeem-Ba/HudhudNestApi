using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Listings.Videos;

namespace HudhudNestApi.Controllers;

/// <summary>
/// One video per listing, uploaded by the browser straight to the media store. The API only issues a signed ticket
/// (upload-session), then verifies the stored file (confirm). Failures map to 403/404/409/422 through the global
/// exception middleware; the 422 body carries stable errorCodes the app translates.
/// </summary>
[ApiController]
[Route("api/properties/{propertyId:guid}/video")]
[Authorize]
public sealed class PropertyVideoController : ControllerBase
{
    private readonly ISender _sender;

    public PropertyVideoController(ISender sender) => _sender = sender;

    public sealed record ConfirmVideoRequest(Guid SessionId);

    [HttpPost("upload-session")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(PropertyVideoUploadSessionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateUploadSession(Guid propertyId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _sender.Send(new CreatePropertyVideoUploadSessionCommand(propertyId, userId.Value), ct));
    }

    [HttpPost("confirm")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(PropertyVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Confirm(Guid propertyId, [FromBody] ConfirmVideoRequest body, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        if (body is null || body.SessionId == Guid.Empty) return BadRequest(new { message = "sessionId is required." });
        return Ok(await _sender.Send(new ConfirmPropertyVideoCommand(propertyId, body.SessionId, userId.Value), ct));
    }

    [HttpDelete]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid propertyId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        await _sender.Send(new DeletePropertyVideoCommand(propertyId, userId.Value), ct);
        return NoContent();
    }

    private Guid? GetCurrentUserId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
