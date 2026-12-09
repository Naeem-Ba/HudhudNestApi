using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Application.Properties.DTOs;

namespace HudhudNestApi.Controllers;

/// <summary>
/// The signed-in customer's own buy/rent requests ("my requests"): the list, and the customer's answers about them. Every query is
/// filtered by the user id from the token; a request of somebody else answers 404, exactly like one that does not exist.
/// </summary>
[ApiController]
[Route("api/my-public-leads")]
[Authorize]
public sealed class MyPublicLeadsController : ControllerBase
{
    private readonly ISender _sender;

    public MyPublicLeadsController(ISender sender) => _sender = sender;

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<MyPublicLeadDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _sender.Send(new GetMyPublicLeadsQuery(UserId(), page, pageSize), ct));
    }

    [HttpPost("{leadId:guid}/action")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(MyPublicLeadDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Act(Guid leadId, [FromBody] MyPublicLeadActionRequest? body, CancellationToken ct)
    {
        if (body is null) return BadRequest(new { message = "Request body is required." });
        return Ok(await _sender.Send(new ApplyMyPublicLeadActionCommand(UserId(), leadId, body.Action, body.Note), ct));
    }

    private Guid UserId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : throw new UnauthorizedAccessException();
}
