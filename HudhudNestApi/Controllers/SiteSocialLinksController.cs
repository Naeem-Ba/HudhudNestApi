using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Site;
using HudhudNestApi.Domain.Site;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// The official social accounts shown in the site footer. Reading is public and returns only links an administrator turned
/// on; nothing is seeded, so an account that was never entered can never appear. Writing is Admin-only. There is no delete: a link is hidden by turning it off (rows are never removed, like the rest of the schema).
/// </summary>
[ApiController]
public sealed class SiteSocialLinksController : ControllerBase
{
    private readonly ISender _sender;

    public SiteSocialLinksController(ISender sender) => _sender = sender;

    [HttpGet("api/site/social-links")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(IReadOnlyList<PublicSocialLinkDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPublic(CancellationToken ct)
        => Ok(await _sender.Send(new GetPublicSocialLinksQuery(), ct));

    [HttpGet("api/admin/site/social-links")]
    [Authorize(Roles = RoleNames.Admin)]
    [ProducesResponseType(typeof(IReadOnlyList<AdminSocialLinkDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAdmin(CancellationToken ct)
        => Ok(await _sender.Send(new GetAdminSocialLinksQuery(), ct));

    [HttpPut("api/admin/site/social-links/{platform}")]
    [Authorize(Roles = RoleNames.Admin)]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AdminSocialLinkDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Save(SiteSocialPlatform platform, [FromBody] SaveSocialLinkRequest body, CancellationToken ct)
        => Ok(await _sender.Send(new SaveSocialLinkCommand(platform, body.Url, body.IsActive, body.SortOrder, AdminId(), Ip()), ct));

    private string? Ip() => HttpContext.Connection.RemoteIpAddress?.ToString();

    private Guid AdminId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : throw new UnauthorizedAccessException();
}
