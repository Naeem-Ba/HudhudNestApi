using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Favorites.Commands.AddFavorite;
using HudhudNestApi.Application.Favorites.Commands.RemoveFavorite;
using HudhudNestApi.Application.Favorites.DTOs;
using HudhudNestApi.Application.Favorites.Queries.GetMyFavorites;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class FavoritesController : ControllerBase
{
    private readonly ISender _sender;

    public FavoritesController(ISender sender)
        => _sender = sender;

    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMyFavorites(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null)
            return Unauthorized();

        var favorites = await _sender.Send(new GetMyFavoritesQuery(userId.Value), ct);
        return Ok(favorites);
    }

    [HttpPost("{propertyId:guid}")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Add(Guid propertyId, CancellationToken ct)
        => AddCore(propertyId, ListingKind.Property, ct);

    /// <summary>Saves a short stay. Same rules and answers as saving a sale/rent listing; the id is a short-stay id.</summary>
    [HttpPost("short-stay/{listingId:guid}")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> AddShortStay(Guid listingId, CancellationToken ct)
        => AddCore(listingId, ListingKind.ShortStay, ct);

    private async Task<IActionResult> AddCore(Guid listingId, ListingKind kind, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null)
            return Unauthorized();

        var result = await _sender.Send(new AddFavoriteCommand(userId.Value, listingId, kind), ct);

        return result.Status switch
        {
            FavoriteMutationStatus.Success => StatusCode(StatusCodes.Status201Created, new { message = result.Message }),
            FavoriteMutationStatus.NotFound => NotFound(new { message = result.Message }),
            FavoriteMutationStatus.Conflict => Conflict(new { message = result.Message }),
            _ => BadRequest(new { message = result.Message })
        };
    }

    [HttpDelete("{propertyId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Remove(Guid propertyId, CancellationToken ct)
        => RemoveCore(propertyId, ListingKind.Property, ct);

    [HttpDelete("short-stay/{listingId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> RemoveShortStay(Guid listingId, CancellationToken ct)
        => RemoveCore(listingId, ListingKind.ShortStay, ct);

    private async Task<IActionResult> RemoveCore(Guid listingId, ListingKind kind, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null)
            return Unauthorized();

        var result = await _sender.Send(new RemoveFavoriteCommand(userId.Value, listingId, kind), ct);

        return result.Status switch
        {
            FavoriteMutationStatus.Success => NoContent(),
            FavoriteMutationStatus.NotFound => NotFound(),
            _ => BadRequest(new { message = result.Message })
        };
    }

    private Guid? GetCurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}
