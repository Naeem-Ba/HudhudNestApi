using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Investments.AgencyOffice;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Controllers;

/// <summary>
/// An office's own workbench for investment projects (audit 2026-12-01, D-02): it prepares a draft on a listing that
/// belongs to it, fills in the financials, attaches the ownership document and, if it is the office owner and the
/// office is verified, sends the project to the administrators. It cannot set the risk assessment, approve, publish
/// or see who showed interest.
///
/// Plain [Authorize], not a role gate: every handler resolves the caller's office from the database, because roles
/// travel inside the access token and lag behind a membership change (see AgenciesController).
/// </summary>
[ApiController]
[Route("api/agency/investments")]
[Authorize]
public sealed class AgencyInvestmentsController : ControllerBase
{
    private readonly ISender _sender;

    public AgencyInvestmentsController(ISender sender) => _sender = sender;

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AgencyInvestmentListDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _sender.Send(new GetAgencyInvestmentsQuery(GetUserId()), ct));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AgencyInvestmentDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        Ok(await _sender.Send(new GetAgencyInvestmentQuery(GetUserId(), id), ct));

    [HttpPost]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateAgencyInvestmentRequest request, CancellationToken ct)
    {
        var id = await _sender.Send(
            new CreateAgencyInvestmentCommand(
                GetUserId(), request.PropertyId, request.Title, request.Description,
                request.ProjectType, request.Currency, HttpContext.Connection.RemoteIpAddress?.ToString()),
            ct);
        return CreatedAtAction(nameof(Get), new { id }, new { id });
    }

    [HttpPut("{id:guid}")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateAgencyInvestmentRequest request, CancellationToken ct)
    {
        await _sender.Send(
            new UpdateAgencyInvestmentCommand(
                GetUserId(), id, request.Title, request.ShortDescription, request.Description, request.ProjectType,
                request.TargetAmount, request.MinimumInvestment, request.MaximumInvestment, request.Currency,
                request.InvestmentTermMonths, request.ExpectedReturnMin, request.ExpectedReturnMax,
                request.StartDate, request.EndDate),
            ct);
        return NoContent();
    }

    [HttpPut("{id:guid}/financials")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetFinancials(Guid id, [FromBody] SetAgencyInvestmentFinancialsRequest request, CancellationToken ct)
    {
        await _sender.Send(
            new SetAgencyInvestmentFinancialsCommand(
                GetUserId(), id, request.PurchasePrice, request.RenovationCost, request.ConstructionCost, request.Taxes,
                request.NotaryCost, request.BrokerCost, request.FinancingCost, request.OperatingCost,
                request.ContingencyReserve, request.ExpectedRevenue, request.ExpectedProfit),
            ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/documents")]
    [EnableRateLimiting("user-write")]
    [RequestSizeLimit(20_000_000)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddDocument(
        Guid id,
        // No [FromForm] on the file: Swashbuckle fails the swagger document on it (see AdminInvestmentsController).
        IFormFile file,
        [FromForm] InvestmentDocumentType documentType,
        CancellationToken ct)
    {
        var upload = new InvestmentDocumentUploadFileDto(file.OpenReadStream(), file.FileName, file.ContentType, file.Length);
        var documentId = await _sender.Send(new AddAgencyInvestmentDocumentCommand(GetUserId(), id, documentType, upload), ct);
        return StatusCode(StatusCodes.Status201Created, new { id = documentId });
    }

    [HttpDelete("{id:guid}/documents/{documentId:guid}")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveDocument(Guid id, Guid documentId, CancellationToken ct)
    {
        await _sender.Send(new RemoveAgencyInvestmentDocumentCommand(GetUserId(), id, documentId), ct);
        return NoContent();
    }

    /// <summary>Sends the project to the administrators. Office owner only; the office must be verified.</summary>
    [HttpPost("{id:guid}/submit")]
    [EnableRateLimiting("user-write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Submit(Guid id, CancellationToken ct)
    {
        await _sender.Send(new SubmitAgencyInvestmentCommand(GetUserId(), id, HttpContext.Connection.RemoteIpAddress?.ToString()), ct);
        return NoContent();
    }

    private Guid GetUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id)
            ? id
            : throw new UnauthorizedAccessException("Missing or invalid authenticated user id claim.");
    }
}

public sealed record CreateAgencyInvestmentRequest(
    Guid PropertyId,
    string Title,
    string Description,
    InvestmentProjectType ProjectType,
    string Currency);

public sealed record UpdateAgencyInvestmentRequest(
    string Title,
    string? ShortDescription,
    string Description,
    InvestmentProjectType ProjectType,
    decimal TargetAmount,
    decimal MinimumInvestment,
    decimal? MaximumInvestment,
    string Currency,
    int InvestmentTermMonths,
    decimal ExpectedReturnMin,
    decimal ExpectedReturnMax,
    DateOnly? StartDate,
    DateOnly? EndDate);

public sealed record SetAgencyInvestmentFinancialsRequest(
    decimal PurchasePrice,
    decimal RenovationCost,
    decimal ConstructionCost,
    decimal Taxes,
    decimal NotaryCost,
    decimal BrokerCost,
    decimal FinancingCost,
    decimal OperatingCost,
    decimal ContingencyReserve,
    decimal ExpectedRevenue,
    decimal ExpectedProfit);
