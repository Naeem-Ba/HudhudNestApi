using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Agencies.DTOs;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// "إدارة بطاقات الصفحة الرئيسية": the marketing team's cards. Admin-only on the class, so every action is authorized on
/// the server; the acting admin always comes from the token. The request body carries only the card's own fields: the
/// status changes only through the dedicated actions (so a client cannot publish by editing), and ids, timestamps,
/// counters and the image come from the server.
/// </summary>
[ApiController]
[Route("api/admin/home-cards")]
[Authorize(Roles = RoleNames.Admin)]
public sealed class AdminHomeCardsController : ControllerBase
{
    private readonly ISender _mediator;

    public AdminHomeCardsController(ISender mediator) => _mediator = mediator;

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<HomeCardAdminDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] bool includeArchived = false, CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetAdminHomeCardsQuery(includeArchived), ct));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(HomeCardAdminDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        => Ok(await _mediator.Send(new GetAdminHomeCardQuery(id), ct));

    /// <summary>The card exactly as the visitor's page would receive it in this language (the page renders it with the real component).</summary>
    [HttpGet("{id:guid}/preview")]
    [ProducesResponseType(typeof(HomeSlideDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview(Guid id, [FromQuery] string language = "ar", CancellationToken ct = default)
        => Ok(await _mediator.Send(new PreviewHomeCardQuery(id, language), ct));

    [HttpGet("{id:guid}/stats")]
    [ProducesResponseType(typeof(HomeCardStatsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Stats(Guid id, [FromQuery] int days = 30, CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetHomeCardStatsQuery(id, Math.Clamp(days, 1, 365)), ct));

    [HttpPost]
    [ProducesResponseType(typeof(HomeCardAdminDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Create([FromBody] HomeCardUpsertRequest body, CancellationToken ct)
        => TryAdmin(out var admin) ? Ok(await _mediator.Send(new SaveHomeCardCommand(null, body, admin, Ip()), ct)) : Unauthorized();

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(HomeCardAdminDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, [FromBody] HomeCardUpsertRequest body, CancellationToken ct)
        => TryAdmin(out var admin) ? Ok(await _mediator.Send(new SaveHomeCardCommand(id, body, admin, Ip()), ct)) : Unauthorized();

    [HttpPost("{id:guid}/publish")]
    public Task<IActionResult> Publish(Guid id, CancellationToken ct) => Change(id, HomeCardTransition.Publish, ct);

    [HttpPost("{id:guid}/pause")]
    public Task<IActionResult> Pause(Guid id, CancellationToken ct) => Change(id, HomeCardTransition.Pause, ct);

    [HttpPost("{id:guid}/archive")]
    public Task<IActionResult> Archive(Guid id, CancellationToken ct) => Change(id, HomeCardTransition.Archive, ct);

    [HttpPost("{id:guid}/unarchive")]
    public Task<IActionResult> Unarchive(Guid id, CancellationToken ct) => Change(id, HomeCardTransition.Unarchive, ct);

    /// <summary>Only an archived card can be deleted (409 otherwise): a campaign is never lost by one click.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (!TryAdmin(out var admin)) return Unauthorized();
        await _mediator.Send(new DeleteHomeCardCommand(id, admin, Ip()), ct);
        return NoContent();
    }

    // No [FromForm] here: Swashbuckle fails the whole swagger document on [FromForm] with IFormFile (same as the agency logo).
    [HttpPost("{id:guid}/image")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> SetImage(Guid id, IFormFile? file, CancellationToken ct)
    {
        if (!TryAdmin(out var admin)) return Unauthorized();
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No image was uploaded." });

        var dto = new SetAgencyLogoFileDto(file.OpenReadStream(), file.FileName, file.ContentType, file.Length);
        var result = await _mediator.Send(new SetHomeCardImageCommand(id, dto, admin, Ip()), ct);
        return result.Succeeded ? Ok(result.Card) : BadRequest(new { message = result.Error });
    }

    [HttpDelete("{id:guid}/image")]
    public async Task<IActionResult> RemoveImage(Guid id, CancellationToken ct)
    {
        if (!TryAdmin(out var admin)) return Unauthorized();
        var result = await _mediator.Send(new SetHomeCardImageCommand(id, null, admin, Ip()), ct);
        return result.Succeeded ? Ok(result.Card) : BadRequest(new { message = result.Error });
    }

    private async Task<IActionResult> Change(Guid id, HomeCardTransition transition, CancellationToken ct)
        => TryAdmin(out var admin)
            ? Ok(await _mediator.Send(new ChangeHomeCardStatusCommand(id, transition, admin, Ip()), ct))
            : Unauthorized();

    private bool TryAdmin(out Guid adminId)
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out adminId);

    private string? Ip() => HttpContext.Connection.RemoteIpAddress?.ToString();
}
