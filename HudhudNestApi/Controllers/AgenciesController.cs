using System.Security.Claims;

using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Agencies.Commands.AcceptAgencyInvitation;
using HudhudNestApi.Application.Agencies.Commands.CreateAgency;
using HudhudNestApi.Application.Agencies.Commands.CreateAgencyInvitation;
using HudhudNestApi.Application.Agencies.Commands.CreateAgencyInvitationByContact;
using HudhudNestApi.Application.Agencies.Commands.DeactivateAgency;
using HudhudNestApi.Application.Agencies.Commands.DeclineAgencyInvitation;
using HudhudNestApi.Application.Agencies.Commands.ReactivateAgency;
using HudhudNestApi.Application.Agencies.Commands.RemoveAgencyMember;
using HudhudNestApi.Application.Agencies.Commands.SetAgencyLogo;
using HudhudNestApi.Application.Agencies.Profile;
using HudhudNestApi.Application.Agencies.Commands.TransferAgencyOwnership;
using HudhudNestApi.Application.Agencies.Commands.UpdateAgency;
using HudhudNestApi.Application.Agencies.Analytics;
using HudhudNestApi.Application.Agencies.Branches;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Agencies.DTOs;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.Agencies.Ratings.Commands.RateAgency;
using HudhudNestApi.Application.Agencies.Ratings.DTOs;
using HudhudNestApi.Application.Agencies.Ratings.Queries.GetAgencyRatingEligibility;
using HudhudNestApi.Application.Agencies.Ratings.Queries.GetAgencyRatings;
using HudhudNestApi.Application.Agencies.Queries.GetAgencyBySlug;
using HudhudNestApi.Application.Agencies.Queries.GetAgencySentInvitations;
using HudhudNestApi.Application.Agencies.Queries.GetMyAgency;
using HudhudNestApi.Application.Agencies.Queries.GetMyAgencyInvitations;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Real-estate offices: registration, membership and the public agency page.
///
/// Authorization note — owner-only routes are plain [Authorize], not
/// [Authorize(Roles = AgencyOwner)]. Every handler behind them compares the caller to the
/// target agency's OwnerUserId (ADR-006), which is the real gate: holding the role only
/// says a user owns *an* agency, not *this* one. The role gate added nothing on top of that
/// and did harm: roles travel inside the access token, so a user who had just created an
/// agency or been handed ownership got 403 on every owner action until their token was
/// refreshed. AgencyOwnerRoutesTests pins this so the role gate does not creep back.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public sealed class AgenciesController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IConfiguration _configuration;

    public AgenciesController(IMediator mediator, IConfiguration configuration)
    {
        _mediator = mediator;
        _configuration = configuration;
    }

    // ── GET /api/agencies?search=&governorateId=&...&sort=&page=&pageSize= ──
    // Public offices directory. Anonymous by design (listed in PublicEndpointPolicyTests), same rate
    // limit as the office page. Only active offices whose owner's plan is current or inside the grace
    // period are listed; see AgencyDirectoryReader.
    [HttpGet]
    [AllowAnonymous]
    [EnableRateLimiting("agencies-public")]
    [ProducesResponseType(typeof(PagedResult<AgencyDirectoryItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SearchDirectory(
        [FromQuery] string? search,
        [FromQuery] int? governorateId,
        [FromQuery] int? districtId,
        [FromQuery] int? neighborhoodId,
        [FromQuery] int? propertyTypeId,
        [FromQuery] AgencyDirectoryDeal? deal,
        [FromQuery] bool verifiedOnly = false,
        [FromQuery] double? minRating = null,
        [FromQuery] AgencyDirectorySort sort = AgencyDirectorySort.MostListings,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] double? latitude = null,
        [FromQuery] double? longitude = null,
        [FromQuery] double? radiusKm = null,
        CancellationToken ct = default)
        => Ok(await _mediator.Send(new SearchAgencyDirectoryQuery(new AgencyDirectoryFilter(
            search, governorateId, districtId, neighborhoodId, propertyTypeId, deal,
            verifiedOnly, minRating, sort, page, pageSize, latitude, longitude, radiusKm)), ct));

    // ── GET /api/agencies/directory/map?minLat=&minLng=&maxLat=&maxLng=&verifiedOnly= ──
    // Branches with coordinates of listed offices inside the box (at most 500). Two segments for the same
    // reason as the facets: a single segment would shadow an office whose slug is "map".
    [HttpGet("directory/map")]
    [AllowAnonymous]
    [EnableRateLimiting("agencies-public")]
    [ProducesResponseType(typeof(AgencyMapResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> GetDirectoryMap(
        [FromQuery] double minLat,
        [FromQuery] double minLng,
        [FromQuery] double maxLat,
        [FromQuery] double maxLng,
        [FromQuery] bool verifiedOnly = false,
        CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetAgencyMapQuery(minLat, minLng, maxLat, maxLng, verifiedOnly), ct));

    // ── GET /api/agencies/directory/facets?governorateId=&districtId= ──
    // Places that hold listed offices, with counts, so the directory only offers places with results.
    // Two segments on purpose: a single segment would be shadowed by, or shadow, an office slug.
    [HttpGet("directory/facets")]
    [AllowAnonymous]
    [EnableRateLimiting("agencies-public")]
    [ProducesResponseType(typeof(AgencyDirectoryFacetsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDirectoryFacets(
        [FromQuery] int? governorateId,
        [FromQuery] int? districtId,
        CancellationToken ct = default)
        => Ok(await _mediator.Send(new GetAgencyDirectoryFacetsQuery(governorateId, districtId), ct));

    // ── GET /api/agencies/{slug} ─────────────────────────────────
    // Public agency page. Anonymous by design; must be registered in
    // PublicEndpointPolicyTests.ApprovedAnonymousEndpoints or the build fails.
    //
    // RELEASE-BLOCKERS-AR.md B-7: this had no rate limit at all — an anonymous caller could
    // hit it without limit, for either denial-of-service or bulk scraping every agency page.
    [HttpGet("{slug}")]
    [AllowAnonymous]
    [EnableRateLimiting("agencies-public")]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBySlug(string slug, CancellationToken ct)
    {
        var agency = await _mediator.Send(new GetAgencyBySlugQuery(slug), ct);
        return Ok(agency);
    }

    // ── GET /api/agencies/{agencyId}/ratings?page=&pageSize= ─────────
    // Public ratings of an office (averages are computed in the database). Anonymous by design, so it
    // is in PublicEndpointPolicyTests.ApprovedAnonymousEndpoints and has the same rate limit as the
    // office page. 404 for an unknown or deactivated office, exactly like GET /api/agencies/{slug}.
    [HttpGet("{agencyId:guid}/ratings")]
    [AllowAnonymous]
    [EnableRateLimiting("agencies-public")]
    [ProducesResponseType(typeof(AgencyRatingSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRatings(
        Guid agencyId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var result = await _mediator.Send(new GetAgencyRatingsQuery(agencyId, page, pageSize), ct);
        return Ok(result);
    }

    // ── GET /api/agencies/{agencyId}/ratings/eligibility ─────────
    // What the signed-in caller may do: the office owner and members never can; everyone else needs a
    // completed visit or a message about one of the office's listings. Also returns their own rating, if
    // any, so the form can open pre-filled.
    [HttpGet("{agencyId:guid}/ratings/eligibility")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AgencyRatingEligibilityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRatingEligibility(Guid agencyId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var result = await _mediator.Send(new GetAgencyRatingEligibilityQuery(agencyId, userId.Value), ct);
        return Ok(result);
    }

    // ── POST /api/agencies/{agencyId}/ratings ────────────────────
    // Creates the caller's rating of the office (201) or edits it in place (200). The rater is always
    // the token's user; nothing in the body can name another one.
    [HttpPost("{agencyId:guid}/ratings")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AgencyRatingDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(AgencyRatingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> RateAgency(
        Guid agencyId,
        [FromBody] RateAgencyRequest request,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var result = await _mediator.Send(
            new RateAgencyCommand(
                AgencyId: agencyId,
                RaterId: userId.Value,
                Service: request.Service,
                Professionalism: request.Professionalism,
                Reliability: request.Reliability,
                OverallExperience: request.OverallExperience,
                Comment: request.Comment),
            ct);

        return StatusCode(result.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK, result.Rating);
    }

    // ── GET /api/agencies/me ─────────────────────────────────────
    // The caller's own agency, or 204 when they are independent.
    //
    // 204 rather than 404: "you do not belong to an agency" is a normal state for most
    // accounts, and reporting it as Not Found would have every client treating the default
    // case as an error.
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> GetMine(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var agency = await _mediator.Send(new GetMyAgencyQuery(userId.Value), ct);

        return agency is null ? NoContent() : Ok(agency);
    }

    // ── POST /api/agencies ───────────────────────────────────────
    // Register an agency. Any authenticated user may do this once; the AgencyOwner role is
    // granted by the handler as a result, so it cannot be required here.
    [HttpPost]
    [Authorize]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(
        [FromBody] CreateAgencyRequest request,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var agency = await _mediator.Send(
            new CreateAgencyCommand(
                Name: request.Name,
                Slug: request.Slug,
                CountryCode: request.CountryCode,
                Description: request.Description,
                ContactEmail: request.ContactEmail,
                ContactPhone: request.ContactPhone,
                City: request.City,
                LicenseNumber: request.LicenseNumber,
                RequestingUserId: userId.Value,
                IpAddress: GetClientIp(),
                GovernorateId: request.GovernorateId,
                DistrictId: request.DistrictId,
                NeighborhoodId: request.NeighborhoodId),
            ct);

        return CreatedAtAction(nameof(GetBySlug), new { slug = agency.Slug }, agency);
    }

    // ── PUT /api/agencies/{agencyId} ──────────────────────────────
    // Owner-only profile edit. RELEASE-BLOCKERS-AR.md B-4: Agency.UpdateProfile already
    // existed on the domain entity — this is the missing thin command layer around it.
    [HttpPut("{agencyId:guid}")]
    [Authorize]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        Guid agencyId,
        [FromBody] UpdateAgencyRequest request,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var agency = await _mediator.Send(
            new UpdateAgencyCommand(
                AgencyId: agencyId,
                Name: request.Name,
                Description: request.Description,
                ContactEmail: request.ContactEmail,
                ContactPhone: request.ContactPhone,
                City: request.City,
                RequestingUserId: userId.Value,
                GovernorateId: request.GovernorateId,
                DistrictId: request.DistrictId,
                NeighborhoodId: request.NeighborhoodId),
            ct);

        return Ok(agency);
    }

    // ── POST /api/agencies/{agencyId}/branches ─────────────────────
    // Owner-only branch management. Each call answers with the office's whole branch list, so the client
    // never has to guess which branch became main.
    [HttpPost("{agencyId:guid}/branches")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(IReadOnlyList<AgencyBranchDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> AddBranch(Guid agencyId, [FromBody] AgencyBranchInput request, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _mediator.Send(new AddAgencyBranchCommand(agencyId, userId.Value, request), ct));
    }

    // ── PUT /api/agencies/{agencyId}/branches/{branchId} ───────────
    [HttpPut("{agencyId:guid}/branches/{branchId:guid}")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(IReadOnlyList<AgencyBranchDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> UpdateBranch(
        Guid agencyId, Guid branchId, [FromBody] AgencyBranchInput request, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _mediator.Send(new UpdateAgencyBranchCommand(agencyId, branchId, userId.Value, request), ct));
    }

    // ── DELETE /api/agencies/{agencyId}/branches/{branchId} ────────
    [HttpDelete("{agencyId:guid}/branches/{branchId:guid}")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(IReadOnlyList<AgencyBranchDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteBranch(Guid agencyId, Guid branchId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _mediator.Send(new DeleteAgencyBranchCommand(agencyId, branchId, userId.Value), ct));
    }

    // ── DELETE /api/agencies/{agencyId} ───────────────────────────
    // "Delete" maps to the agency's existing reversible Deactivate() — see B-4's decision
    // note on DeactivateAgencyCommand. Idempotent: deactivating twice is not an error.
    // ── Office QR code and statistics (P3) ──────────────────────────────────────────────────────

    // GET /api/agencies/qr/{code} — public. Resolves a printed QR code to the office slug and records the
    // scan (same counting rules as listing views). Never cached: every call is a scan.
    [HttpGet("qr/{code}")]
    [AllowAnonymous]
    [EnableRateLimiting("listing-views")]
    [ProducesResponseType(typeof(AgencyQrResolutionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResolveQrCode(string code, CancellationToken ct)
    {
        var result = await _mediator.Send(new ResolveAgencyQrCodeCommand(code, AudienceRequest.From(HttpContext, _configuration)), ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(result);
    }

    // POST /api/agencies/{agencyId}/events — public. One action on the office page: a view (with where it
    // came from), a contact button, a listing opened, a share. Deduped per visitor and cooldown window.
    [HttpPost("{agencyId:guid}/events")]
    [AllowAnonymous]
    [EnableRateLimiting("listing-views")]
    [ProducesResponseType(typeof(AgencyEventResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> RecordProfileEvent(Guid agencyId, [FromBody] AgencyProfileEventRequest body, CancellationToken ct)
    {
        var result = await _mediator.Send(new RecordAgencyProfileEventCommand(
            agencyId, body.Type, body.Channel ?? AgencyEventChannel.None, body.Source ?? AgencyEventSource.None,
            AudienceRequest.From(HttpContext, _configuration)), ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(result);
    }

    // GET /api/agencies/{agencyId}/qr — owner only. The office's permanent QR code, created on first call.
    [HttpGet("{agencyId:guid}/qr")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AgencyQrCodeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetQrCode(Guid agencyId, CancellationToken ct)
    {
        if (GetCurrentUserId() is not { } userId)
            return Unauthorized();
        return Ok(await _mediator.Send(new GetOrCreateAgencyQrCodeCommand(agencyId, userId), ct));
    }

    // GET /api/agencies/{agencyId}/stats?days=7|30|90 — owner only.
    [HttpGet("{agencyId:guid}/stats")]
    [Authorize]
    [ProducesResponseType(typeof(AgencyStatsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> GetStats(Guid agencyId, [FromQuery] int days = 30, CancellationToken ct = default)
    {
        if (GetCurrentUserId() is not { } userId)
            return Unauthorized();
        return Ok(await _mediator.Send(new GetAgencyStatsQuery(agencyId, userId, days), ct));
    }

    [HttpDelete("{agencyId:guid}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Deactivate(Guid agencyId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        await _mediator.Send(
            new DeactivateAgencyCommand(AgencyId: agencyId, RequestingUserId: userId.Value),
            ct);

        return NoContent();
    }

    // ── POST /api/agencies/{agencyId}/reactivate ──────────────────
    // Owner-only reversal of the DELETE above. Idempotent, same as Deactivate.
    [HttpPost("{agencyId:guid}/reactivate")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reactivate(Guid agencyId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        await _mediator.Send(
            new ReactivateAgencyCommand(AgencyId: agencyId, RequestingUserId: userId.Value),
            ct);

        return NoContent();
    }

    // ── POST /api/agencies/{agencyId}/transfer-ownership ──────────
    // Owner-only. B-4b: Agency.TransferOwnership already existed on the domain entity —
    // this is the missing thin command layer, same shape as Update above. The new owner
    // must already be a member of this agency (see the command's doc comment) — nothing
    // here can attach a new member on its own.
    [HttpPost("{agencyId:guid}/transfer-ownership")]
    [Authorize]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> TransferOwnership(
        Guid agencyId,
        [FromBody] TransferAgencyOwnershipRequest request,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var agency = await _mediator.Send(
            new TransferAgencyOwnershipCommand(
                AgencyId: agencyId,
                NewOwnerUserId: request.NewOwnerUserId,
                RequestingUserId: userId.Value,
                IpAddress: GetClientIp()),
            ct);

        return Ok(agency);
    }

    // ── POST /api/agencies/{agencyId}/logo ─────────────────────────
    // Owner-only, multipart/form-data. B-4b: Agency.SetLogo already existed on the domain
    // entity — this is the missing thin command layer. Same shape as
    // POST /api/Users/me/avatar (UsersController): IFormFile → DTO that does not know
    // ASP.NET → Command → Handler validates and uploads via IMediaStorageService.
    [HttpPost("{agencyId:guid}/logo")]
    [Authorize]
    [RequestSizeLimit(2_500_000)]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetLogo(
        Guid agencyId,
        // No [FromForm] here: Swashbuckle throws "[FromForm] attribute used with IFormFile"
        // and fails the whole /swagger/v1/swagger.json document — see UploadAvatar above.
        IFormFile? file,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        if (file is null || file.Length == 0)
            return BadRequest(new { message = "لم يتم رفع أي صورة." });

        var fileDto = new SetAgencyLogoFileDto(
            file.OpenReadStream(),
            file.FileName,
            file.ContentType,
            file.Length);

        var result = await _mediator.Send(
            new SetAgencyLogoCommand(agencyId, userId.Value, fileDto), ct);

        return result.Status switch
        {
            SetAgencyLogoStatus.Success => Ok(result.Agency),
            SetAgencyLogoStatus.NotFound => NotFound(),
            SetAgencyLogoStatus.Forbidden => Forbid(),
            SetAgencyLogoStatus.ValidationFailed => BadRequest(new { message = result.Message }),
            SetAgencyLogoStatus.StorageFailed => BadRequest(new { message = result.Message }),
            _ => BadRequest(new { message = result.Message })
        };
    }

    // ── POST/DELETE /api/agencies/{agencyId}/cover ─────────────────
    // Offices directory P4. Owner-only banner image: the logo's upload path with a 5 MB limit and its own
    // folder (SetAgencyLogoCommand with Slot = Cover), so validation and cleanup cannot drift apart.
    [HttpPost("{agencyId:guid}/cover")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [RequestSizeLimit(5_500_000)]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetCover(Guid agencyId, IFormFile? file, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        if (file is null || file.Length == 0)
            return BadRequest(new { message = "لم يتم رفع أي صورة." });

        var fileDto = new SetAgencyLogoFileDto(file.OpenReadStream(), file.FileName, file.ContentType, file.Length);
        var result = await _mediator.Send(
            new SetAgencyLogoCommand(agencyId, userId.Value, fileDto, AgencyImageSlot.Cover), ct);

        return result.Status switch
        {
            SetAgencyLogoStatus.Success => Ok(result.Agency),
            SetAgencyLogoStatus.NotFound => NotFound(),
            SetAgencyLogoStatus.Forbidden => Forbid(),
            _ => BadRequest(new { message = result.Message })
        };
    }

    [HttpDelete("{agencyId:guid}/cover")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveCover(Guid agencyId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _mediator.Send(new RemoveAgencyCoverCommand(agencyId, userId.Value), ct));
    }

    // ── PUT /api/agencies/{agencyId}/links ─────────────────────────
    // Offices directory P4. Owner-only: website and social links, replaced as a whole. Invalid links get 422
    // with a code per field; only https links on each network's own domain (and an international WhatsApp
    // number) are stored.
    [HttpPut("{agencyId:guid}/links")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> SetContactLinks(
        Guid agencyId, [FromBody] SetAgencyContactLinksRequest request, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _mediator.Send(
            new SetAgencyContactLinksCommand(agencyId, userId.Value, request.Website, request.Links ?? []), ct));
    }

    // ── PUT /api/agencies/{agencyId}/hours ─────────────────────────
    // Offices directory P4. Owner-only weekly hours: all seven days, or null to clear.
    [HttpPut("{agencyId:guid}/hours")]
    [Authorize]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(typeof(AgencyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> SetWorkingHours(
        Guid agencyId, [FromBody] SetAgencyWorkingHoursRequest request, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _mediator.Send(new SetAgencyWorkingHoursCommand(agencyId, userId.Value, request.Days), ct));
    }

    // ── POST /api/agencies/{agencyId}/invitations ─────────────────
    // Owner invites a user to join. B-2 (RELEASE-BLOCKERS-AR.md): this used to be
    // POST .../members, which attached the user immediately with no consent step. It now
    // only ever creates a Pending AgencyInvitation — see AcceptInvitation for the step
    // that actually creates the membership.
    [HttpPost("{agencyId:guid}/invitations")]
    [Authorize]
    [ProducesResponseType(typeof(AgencyInvitationDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateInvitation(
        Guid agencyId,
        [FromBody] CreateAgencyInvitationRequest request,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var invitation = await _mediator.Send(
            new CreateAgencyInvitationCommand(
                AgencyId: agencyId,
                TargetUserId: request.UserId,
                RequestingUserId: userId.Value,
                IpAddress: GetClientIp()),
            ct);

        return StatusCode(StatusCodes.Status201Created, invitation);
    }

    // ── POST /api/agencies/{agencyId}/invitations/by-contact ──────
    // Same as CreateInvitation, but the owner names the person by the e-mail address or
    // phone number they registered with instead of an opaque user id. Rate-limited on its
    // own policy because, unlike the id route, it answers "is there an account with this
    // contact" — see CreateAgencyInvitationByContactCommand's doc comment.
    [HttpPost("{agencyId:guid}/invitations/by-contact")]
    [Authorize]
    [EnableRateLimiting("agency-invite")]
    [ProducesResponseType(typeof(AgencyInvitationDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CreateInvitationByContact(
        Guid agencyId,
        [FromBody] CreateAgencyInvitationByContactRequest request,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var invitation = await _mediator.Send(
            new CreateAgencyInvitationByContactCommand(
                AgencyId: agencyId,
                Email: request.Email,
                PhoneNumber: request.PhoneNumber,
                RequestingUserId: userId.Value,
                IpAddress: GetClientIp()),
            ct);

        return StatusCode(StatusCodes.Status201Created, invitation);
    }

    // ── GET /api/agencies/{agencyId}/invitations ──────────────────
    // Owner-only: the invitations this agency has sent that are still waiting for an answer.
    [HttpGet("{agencyId:guid}/invitations")]
    [Authorize]
    [ProducesResponseType(typeof(IReadOnlyList<AgencySentInvitationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSentInvitations(Guid agencyId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var invitations = await _mediator.Send(
            new GetAgencySentInvitationsQuery(agencyId, userId.Value), ct);

        return Ok(invitations);
    }

    // ── GET /api/agencies/invitations/mine ────────────────────────
    // The caller's own invitation inbox — never another user's (RequestingUserId always
    // comes from the token, same as GetMine above).
    [HttpGet("invitations/mine")]
    [Authorize]
    [ProducesResponseType(typeof(IReadOnlyList<AgencyInvitationDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyInvitations(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var invitations = await _mediator.Send(new GetMyAgencyInvitationsQuery(userId.Value), ct);

        return Ok(invitations);
    }

    // ── POST /api/agencies/invitations/{invitationId}/accept ─────
    // Only the invited user may accept their own invitation — the handler checks
    // TargetUserId against the token, not against anything the client supplies.
    [HttpPost("invitations/{invitationId:guid}/accept")]
    [Authorize]
    [ProducesResponseType(typeof(AgencyMemberDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AcceptInvitation(Guid invitationId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        var member = await _mediator.Send(
            new AcceptAgencyInvitationCommand(
                InvitationId: invitationId,
                RequestingUserId: userId.Value,
                IpAddress: GetClientIp()),
            ct);

        return Ok(member);
    }

    // ── POST /api/agencies/invitations/{invitationId}/decline ────
    [HttpPost("invitations/{invitationId:guid}/decline")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeclineInvitation(Guid invitationId, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        await _mediator.Send(
            new DeclineAgencyInvitationCommand(
                InvitationId: invitationId,
                RequestingUserId: userId.Value),
            ct);

        return NoContent();
    }

    // ── DELETE /api/agencies/{agencyId}/members/{memberUserId} ───
    // Owner removing a member, or a member leaving. [Authorize] rather than a role gate:
    // a member leaving holds AgencyAgent, not AgencyOwner, and the handler distinguishes
    // the two cases.
    [HttpDelete("{agencyId:guid}/members/{memberUserId:guid}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveMember(
        Guid agencyId,
        Guid memberUserId,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId is null) return Unauthorized();

        await _mediator.Send(
            new RemoveAgencyMemberCommand(
                AgencyId: agencyId,
                MemberUserId: memberUserId,
                RequestingUserId: userId.Value,
                IpAddress: GetClientIp()),
            ct);

        return NoContent();
    }

    private Guid? GetCurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(claim, out var id) ? id : null;
    }

    private string? GetClientIp()
        => HttpContext.Connection.RemoteIpAddress?.ToString();
}

/// <summary>
/// Request body for agency registration. Separate from the command so the caller cannot
/// supply RequestingUserId — that comes from the token, never from the body.
/// </summary>
/// <summary>Body of POST /api/agencies/{agencyId}/ratings. Scores are 1..5; a missing one reads as 0 and is rejected.</summary>
public sealed record RateAgencyRequest(
    int Service,
    int Professionalism,
    int Reliability,
    int OverallExperience,
    string? Comment);

public sealed record CreateAgencyRequest(
    string Name,
    string Slug,
    string CountryCode,
    string? Description,
    string? ContactEmail,
    string? ContactPhone,
    string? City,
    string? LicenseNumber,

    // الموقع الجغرافي المنظَّم — اختياري بالكامل، حفاظًا على مسار الإنشاء القديم أثناء
    // فترة التوافق (انظر CreateAgencyCommand). لا علاقة له بـ City النصي أعلاه، الذي
    // يبقى كما هو.
    int? GovernorateId = null,
    int? DistrictId = null,
    int? NeighborhoodId = null);

/// <summary>Request body for POST .../invitations — who the owner wants to invite.</summary>
public sealed record CreateAgencyInvitationRequest(Guid UserId);

/// <summary>
/// Request body for POST .../invitations/by-contact — exactly one of the two (enforced by
/// CreateAgencyInvitationByContactCommandValidator).
/// </summary>
public sealed record CreateAgencyInvitationByContactRequest(string? Email, string? PhoneNumber);

/// <summary>
/// Request body for POST .../transfer-ownership — who the new owner is. Deliberately the
/// only field: OwnerUserId can never be set through UpdateAgencyRequest, and this is the
/// one place it can move at all.
/// </summary>
public sealed record TransferAgencyOwnershipRequest(Guid NewOwnerUserId);

/// <summary>
/// Request body for agency profile updates — the same fields Agency.UpdateProfile accepts.
/// Slug, CountryCode and LicenseNumber are intentionally absent: the slug is immutable once
/// shared and links to it would break, the country was fixed at creation, and the licence
/// number is a legal field that Agency.SetLicenseNumber's own doc comment says must never be
/// swept along by a bulk profile save. There is currently no endpoint to change the licence
/// number after creation at all — that gap is real but out of scope for this change.
/// </summary>
public sealed record UpdateAgencyRequest(
    string Name,
    string? Description,
    string? ContactEmail,
    string? ContactPhone,
    string? City,

    // الموقع الجغرافي المنظَّم. نفس دلالة UpdateAgencyCommand: استبدال كامل، فما يُرسل
    // هنا — بما فيه null — يحل محل القيمة الحالية دومًا. أرسل الموقع الحالي كاملاً حتى
    // عند تعديل حقل آخر فقط، وإلا سيُمسح.
    int? GovernorateId = null,
    int? DistrictId = null,
    int? NeighborhoodId = null);

/// <summary>Body of POST /api/agencies/{id}/events. Enums travel as strings.</summary>
public sealed record AgencyProfileEventRequest(
    AgencyProfileEventType Type,
    AgencyEventChannel? Channel,
    AgencyEventSource? Source);

/// <summary>PUT /api/agencies/{id}/links body (offices directory P4).</summary>
public sealed record SetAgencyContactLinksRequest(string? Website, IReadOnlyList<AgencySocialLinkInput>? Links);

/// <summary>PUT /api/agencies/{id}/hours body: all seven days, or null to clear the hours.</summary>
public sealed record SetAgencyWorkingHoursRequest(IReadOnlyList<HudhudNestApi.Domain.Agencies.Profile.AgencyWorkingDay>? Days);
