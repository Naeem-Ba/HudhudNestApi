using HudhudNestApi.Application.Administration;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Services.Commands.CreateServiceProvider;
using HudhudNestApi.Application.Services.Commands.ReportServiceReview;
using HudhudNestApi.Application.Services.Commands.SetServiceProviderVerified;
using HudhudNestApi.Application.Services.Commands.UpdateServiceProviderProfile;
using HudhudNestApi.Application.Services.DTOs;
using HudhudNestApi.Application.Services.Queries.GetMyServiceProvider;
using HudhudNestApi.Application.Services.Queries.GetProviderReviews;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class ServiceProvidersController : ControllerBase
{
    private readonly ISender _mediator;

    public ServiceProvidersController(ISender mediator) => _mediator = mediator;

    /// <summary>Admin-only — onboards a business as a marketplace ServiceProvider.</summary>
    [HttpPost]
    [Authorize(Roles = RoleNames.Admin)]
    [ProducesResponseType(typeof(ServiceProviderDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateServiceProviderRequest dto, [FromServices] IAdministrativeDecisionEngine decisions, CancellationToken ct)
    {
        // There is no provider yet, so the rule looks at the person and the office it is created for.
        await decisions.EnsureNoConflictAsync(CentralSubject.User, dto.UserId, "ServiceProviders.Create", GetUserId(), ownRightAllowed: false, ct);
        if (dto.AgencyId is { } agencyId)
            await decisions.EnsureNoConflictAsync(CentralSubject.Agency, agencyId, "ServiceProviders.Create", GetUserId(), ownRightAllowed: false, ct);

        var result = await _mediator.Send(
            new CreateServiceProviderCommand(
                dto.UserId, dto.AgencyId, dto.DisplayName, dto.Bio, dto.ContactEmail, dto.ContactPhone,
                dto.ApprovedCategories, dto.CoverageGovernorateIds),
            ct);

        return CreatedAtAction(nameof(GetMine), result);
    }

    [HttpGet("me")]
    [ProducesResponseType(typeof(ServiceProviderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> GetMine(CancellationToken ct)
    {
        var result = await _mediator.Send(new GetMyServiceProviderQuery(GetUserId()), ct);
        return result is null ? NoContent() : Ok(result);
    }

    [HttpPut("me")]
    [ProducesResponseType(typeof(ServiceProviderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateMine([FromBody] UpdateServiceProviderProfileRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new UpdateServiceProviderProfileCommand(
                GetUserId(), dto.DisplayName, dto.Bio, dto.ContactEmail, dto.ContactPhone),
            ct);

        return Ok(result);
    }

    /// <summary>Admin-only — sets the graded verification level. Never a plain "verified" flag.</summary>
    [HttpPut("{id:guid}/verification")]
    [Authorize(Roles = RoleNames.Admin)]
    [ProducesResponseType(typeof(ServiceProviderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetVerification(
        Guid id, [FromBody] SetServiceProviderVerifiedRequest dto, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId)) return Unauthorized();
        var result = await _mediator.Send(
            new SetServiceProviderVerifiedCommand(id, dto.Level, adminId, HttpContext.Connection.RemoteIpAddress?.ToString()), ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}/reviews")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(IReadOnlyList<ServiceReviewDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetReviews(
        Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        [FromQuery] ServiceReviewSort sort = ServiceReviewSort.Newest, [FromQuery] ServiceCategory? category = null,
        CancellationToken ct = default)
    {
        var result = await _mediator.Send(new GetProviderReviewsQuery(id, page, pageSize, sort, category), ct);
        return Ok(result);
    }

    /// <summary>Average, count, star distribution and per-criterion averages of the visible reviews.</summary>
    [HttpGet("{id:guid}/reviews/summary")]
    [AllowAnonymous]
    [EnableRateLimiting("public-read")]
    [ProducesResponseType(typeof(ServiceReviewSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetReviewSummary(Guid id, CancellationToken ct)
        => Ok(await _mediator.Send(new GetProviderReviewSummaryQuery(id), ct));

    /// <summary>Flags a visible review for an admin. Hides nothing by itself.</summary>
    [HttpPost("reviews/{reviewId:guid}/report")]
    [EnableRateLimiting("service-review-reports")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReportReview(Guid reviewId, [FromBody] ReportServiceReviewRequest dto, CancellationToken ct)
    {
        await _mediator.Send(new ReportServiceReviewCommand(reviewId, GetUserId(), dto.Reason, dto.Note), ct);
        return NoContent();
    }

    private Guid GetUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub")
            ?? User.FindFirstValue("userId");

        if (Guid.TryParse(raw, out var userId))
            return userId;

        throw new UnauthorizedAccessException("Missing or invalid authenticated user id claim.");
    }
}

public sealed record CreateServiceProviderRequest(
    Guid UserId,
    Guid? AgencyId,
    string DisplayName,
    string? Bio,
    string? ContactEmail,
    string? ContactPhone,
    IReadOnlyList<ServiceCategory>? ApprovedCategories = null,
    IReadOnlyList<int>? CoverageGovernorateIds = null);

public sealed record UpdateServiceProviderProfileRequest(
    string DisplayName,
    string? Bio,
    string? ContactEmail,
    string? ContactPhone);

public sealed record SetServiceProviderVerifiedRequest(ServiceProviderVerificationLevel Level);
