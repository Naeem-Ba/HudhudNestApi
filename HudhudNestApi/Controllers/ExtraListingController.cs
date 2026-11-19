using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Listings.ExtraListing;

namespace HudhudNestApi.Controllers;

/// <summary>
/// An owner on the free plan who has reached the plan's limit pays a small one-off fee to publish ONE more listing. Recording
/// the request grants nothing (there is no payment gateway): an administrator confirms the payment in
/// <c>/api/admin/payment-requests</c>, after which creating the listing spends the permission.
/// </summary>
[ApiController]
[Route("api/extra-listing")]
[Authorize]
public sealed class ExtraListingController : ControllerBase
{
    private readonly ExtraListingService _service;

    public ExtraListingController(ExtraListingService service) => _service = service;

    // GET /api/extra-listing — can the owner buy one more listing, is a request waiting, how many paid permissions are unspent.
    [HttpGet]
    [ProducesResponseType(typeof(ExtraListingStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStatus(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _service.GetStatusAsync(userId.Value, ct));
    }

    // POST /api/extra-listing/request — records what the owner owes. 202: nothing changes until an administrator confirms.
    [HttpPost("request")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(ExtraListingQuoteDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequestExtraListing(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        return Accepted(await _service.RequestAsync(userId.Value, ct));
    }

    private Guid? GetCurrentUserId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
