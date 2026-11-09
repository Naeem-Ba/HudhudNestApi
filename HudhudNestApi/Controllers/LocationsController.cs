using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Locations;

namespace HudhudNestApi.Controllers;

/// <summary>
/// The location catalog: governorate &gt; city &gt; district &gt; neighborhood &gt; street, any level optional except the governorate.
/// Reads are public reference data. Map lookups and proposals need an account (they spend the external provider's
/// quota); the catalog itself never depends on the provider being reachable.
/// </summary>
[ApiController]
[Route("api/locations")]
public sealed class LocationsController : ControllerBase
{
    private readonly ILocationCatalog _catalog;
    private readonly ILocationEngine _engine;
    private readonly ILocationRequestService _requests;

    public LocationsController(ILocationCatalog catalog, ILocationEngine engine, ILocationRequestService requests)
    {
        _catalog = catalog;
        _engine = engine;
        _requests = requests;
    }

    [HttpGet("countries")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    public async Task<IActionResult> GetCountries(CancellationToken ct) => Ok(await _catalog.GetCountriesAsync(ct));

    /// <summary>Direct children of a place; with no parentId, the countries (or a country's top level when countryCode is given).</summary>
    [HttpGet("children")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    public async Task<IActionResult> GetChildren([FromQuery] int? parentId, [FromQuery] string? type, [FromQuery] string? countryCode, CancellationToken ct)
        => Ok(await _catalog.GetChildrenAsync(parentId, Safe(type, 20), Safe(countryCode, 2), ct));

    /// <summary>All places of one level inside an ancestor, skipping levels that do not exist on the way.</summary>
    [HttpGet("descendants")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    public async Task<IActionResult> GetDescendants([FromQuery] int ancestorId, [FromQuery] string type, [FromQuery] string? q, [FromQuery] int limit = 200, CancellationToken ct = default)
        => Ok(await _catalog.GetDescendantsAsync(ancestorId, Safe(type, 20) ?? string.Empty, Safe(q, 100), limit, ct));

    /// <summary>Autocomplete over the catalog only (every name and alias, Arabic/English/German). Never calls an external provider.</summary>
    [HttpGet("search")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    public async Task<IActionResult> Search(
        [FromQuery] string q, [FromQuery] int? parentId, [FromQuery] string? types, [FromQuery] string? countryCode,
        [FromQuery] int limit = 10, CancellationToken ct = default)
    {
        var list = string.IsNullOrWhiteSpace(types) ? null : types.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6).ToList();
        return Ok(await _catalog.SearchAsync(Safe(q, 100) ?? string.Empty, parentId, list, Safe(countryCode, 2), limit, ct));
    }

    [HttpGet("{id:int}")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
        => await _catalog.GetAsync(id, ct) is { } location ? Ok(location) : NotFound();

    [HttpGet("{id:int}/hierarchy")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    public async Task<IActionResult> GetHierarchy(int id, CancellationToken ct)
    {
        var path = await _catalog.GetHierarchyAsync(id, ct);
        return path.Count == 0 ? NotFound() : Ok(path);
    }

    /// <summary>
    /// "Search on the map": catalog matches first, then the external provider. The provider is only asked when the
    /// caller explicitly searches; typing in a field uses <c>search</c> instead.
    /// </summary>
    [HttpPost("map/search")]
    [Authorize]
    [EnableRateLimiting("location-geocode")]
    public async Task<IActionResult> MapSearch([FromBody] MapSearchRequest request, CancellationToken ct)
    {
        var query = Safe(request.Query, 150);
        if (string.IsNullOrWhiteSpace(query) || query.Length < 3)
            return BadRequest(new { message = "Type at least three characters." });

        return Ok(await _engine.SearchMapAsync(query, request.ParentId, Safe(request.CountryCode, 2) ?? "SY", request.Language ?? "ar", includeProvider: true, ct));
    }

    /// <summary>Address suggestion for a pin: which catalog place it falls in and which levels the map knows that we do not.</summary>
    [HttpPost("map/reverse")]
    [Authorize]
    [EnableRateLimiting("location-geocode")]
    public async Task<IActionResult> Reverse([FromBody] ReverseRequest request, CancellationToken ct)
    {
        if (request.Latitude is < -90 or > 90 || request.Longitude is < -180 or > 180)
            return BadRequest(new { message = "The coordinates are out of range." });

        return Ok(await _engine.ReverseAsync(request.Latitude, request.Longitude, request.Language ?? "ar", ct));
    }

    /// <summary>Propose a place that is not in the catalog. Never blocks the listing; the answer says whether it was approved by rule or sent to review.</summary>
    [HttpPost("requests")]
    [Authorize]
    [EnableRateLimiting("location-requests")]
    public async Task<IActionResult> Submit([FromBody] SubmitLocationRequestDto request, CancellationToken ct)
    {
        if (UserId() is not { } userId) return Unauthorized();
        return Ok(await _requests.SubmitAsync(userId, request, ct));
    }

    [HttpGet("requests/mine")]
    [Authorize]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (UserId() is not { } userId) return Unauthorized();
        return Ok(await _requests.GetMineAsync(userId, ct));
    }

    private Guid? UserId() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : null;

    // NUL and control characters never reach the database (PostgreSQL rejects NUL).
    private static string? Safe(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Any(char.IsControl)) return null;
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}

public sealed record MapSearchRequest(string Query, int? ParentId, string? CountryCode, string? Language);

public sealed record ReverseRequest(decimal Latitude, decimal Longitude, string? Language);
