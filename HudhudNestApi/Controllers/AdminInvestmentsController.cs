using HudhudNestApi.Application.Administration;
using HudhudNestApi.Security.RegionalAdministration;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Investments.Commands.AddInvestmentDocument;
using HudhudNestApi.Application.Investments.Commands.AddInvestmentUpdate;
using HudhudNestApi.Application.Investments.Commands.ApproveInvestmentProject;
using HudhudNestApi.Application.Investments.Commands.AssignInvestmentOfferingAgency;
using HudhudNestApi.Application.Investments.Commands.VerifyInvestmentOwnership;
using HudhudNestApi.Application.Investments.Commands.CloseInvestmentProject;
using HudhudNestApi.Application.Investments.Commands.CreateInvestmentProject;
using HudhudNestApi.Application.Investments.Commands.PublishInvestmentProject;
using HudhudNestApi.Application.Investments.Commands.RejectInvestmentProject;
using HudhudNestApi.Application.Investments.Commands.RemoveInvestmentDocument;
using HudhudNestApi.Application.Investments.Commands.ResumeInvestmentProject;
using HudhudNestApi.Application.Investments.Commands.ScheduleInvestmentProject;
using HudhudNestApi.Application.Investments.Commands.SetInvestmentDocumentVisibility;
using HudhudNestApi.Application.Investments.Commands.SetInvestmentProjectFinancials;
using HudhudNestApi.Application.Investments.Commands.SetInvestmentProjectRiskAssessment;
using HudhudNestApi.Application.Investments.Commands.SubmitInvestmentProjectForReview;
using HudhudNestApi.Application.Investments.Commands.SuspendInvestmentProject;
using HudhudNestApi.Application.Investments.Commands.UpdateInvestmentProgress;
using HudhudNestApi.Application.Investments.Commands.UpdateInvestmentProject;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Queries.GetAdminInvestmentDocuments;
using HudhudNestApi.Application.Investments.Queries.GetAdminInvestmentProjects;
using HudhudNestApi.Application.Investments.Queries.GetAdminInvestmentInterests;
using HudhudNestApi.Application.Investments.Queries.GetInvestmentProjectReview;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Admin/staff management of Investment Discovery projects — creation, the review/publish
/// workflow, and financials/risk/document/update management. State transitions are explicit
/// Commands, never an arbitrary PUT of Status (Phase 1 spec §5/§14).
/// </summary>
[ApiController]
[ServiceFilter(typeof(HudhudNestApi.Filters.AdminAuditFilter))]
[Route("api/admin/investments")]
[Authorize(Roles = RoleNames.Admin)]
public sealed class AdminInvestmentsController : ControllerBase
{
    private readonly ISender _sender;

    public AdminInvestmentsController(ISender sender) => _sender = sender;

    [HttpGet("projects")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetProjects([FromQuery] AdminInvestmentProjectFilterDto filter, CancellationToken ct)
    {
        var result = await _sender.Send(new GetAdminInvestmentProjectsQuery(filter), ct);
        return Ok(result);
    }

    [HttpGet("projects/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProjectReview(Guid id, CancellationToken ct)
    {
        var review = await _sender.Send(new GetInvestmentProjectReviewQuery(id), ct);
        return review is null ? NotFound() : Ok(review);
    }

    [HttpPost("projects")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateProject([FromBody] CreateInvestmentProjectRequest request, CancellationToken ct)
    {
        var id = await _sender.Send(
            new CreateInvestmentProjectCommand(
                request.PropertyId, GetUserId(), request.Title, request.Description,
                request.ProjectType, request.Currency, request.OfferingAgencyId),
            ct);

        return CreatedAtAction(nameof(GetProjectReview), new { id }, new { id });
    }

    [HttpPut("projects/{id:guid}")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateProject(Guid id, [FromBody] UpdateInvestmentProjectRequest request, CancellationToken ct)
    {
        await _sender.Send(
            new UpdateInvestmentProjectCommand(
                id, request.Title, request.ShortDescription, request.Description, request.ProjectType,
                request.TargetAmount, request.MinimumInvestment, request.MaximumInvestment, request.Currency,
                request.InvestmentTermMonths, request.ExpectedReturnMin, request.ExpectedReturnMax,
                request.StartDate, request.EndDate, request.RaisedAmount),
            ct);
        return NoContent();
    }

    // ── Workflow ──────────────────────────────────────────────────

    [HttpPost("projects/{id:guid}/submit-review")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SubmitForReview(Guid id, CancellationToken ct)
    {
        await _sender.Send(new SubmitInvestmentProjectForReviewCommand(id), ct);
        return NoContent();
    }

    /// <summary>Names or changes the office that offers the project (only while it is a draft or returned).</summary>
    [HttpPut("projects/{id:guid}/offering-agency")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AssignOfferingAgency(Guid id, [FromBody] AssignInvestmentOfferingAgencyRequest request, CancellationToken ct)
    {
        await _sender.Send(new AssignInvestmentOfferingAgencyCommand(id, request.AgencyId), ct);
        return NoContent();
    }

    /// <summary>An administrator confirms the office's ownership or authority over the property. The creator of the
    /// project cannot do this (403, separation of duties).</summary>
    [HttpPost("projects/{id:guid}/verify-ownership")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> VerifyOwnership(Guid id, [FromBody] VerifyInvestmentOwnershipRequest request, CancellationToken ct)
    {
        await _sender.Send(new VerifyInvestmentOwnershipCommand(id, GetUserId(), request.Note, HttpContext.Connection.RemoteIpAddress?.ToString()), ct);
        return NoContent();
    }

    [HttpPost("projects/{id:guid}/approve")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct)
    {
        await _sender.Send(new ApproveInvestmentProjectCommand(id, GetUserId()), ct);
        return NoContent();
    }

    [HttpPost("projects/{id:guid}/reject")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectInvestmentProjectRequest request, CancellationToken ct)
    {
        await _sender.Send(new RejectInvestmentProjectCommand(id, request.Reason), ct);
        return NoContent();
    }

    [HttpPost("projects/{id:guid}/schedule")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Schedule(Guid id, [FromBody] ScheduleInvestmentProjectRequest request, CancellationToken ct)
    {
        await _sender.Send(new ScheduleInvestmentProjectCommand(id, request.ScheduledPublishAt, GetUserId()), ct);
        return NoContent();
    }

    [HttpPost("projects/{id:guid}/publish")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Publish(Guid id, CancellationToken ct)
    {
        await _sender.Send(new PublishInvestmentProjectCommand(id, GetUserId()), ct);
        return NoContent();
    }

    [HttpPost("projects/{id:guid}/suspend")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Suspend(Guid id, CancellationToken ct)
    {
        await _sender.Send(new SuspendInvestmentProjectCommand(id), ct);
        return NoContent();
    }

    [HttpPost("projects/{id:guid}/resume")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Resume(Guid id, CancellationToken ct)
    {
        await _sender.Send(new ResumeInvestmentProjectCommand(id), ct);
        return NoContent();
    }

    /// <summary>Corrects the informational raised-amount figure of a project past the editing stage.</summary>
    [HttpPut("projects/{id:guid}/progress")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateProgress(Guid id, [FromBody] UpdateInvestmentProgressRequest request, CancellationToken ct)
    {
        await _sender.Send(new UpdateInvestmentProgressCommand(id, request.RaisedAmount, GetUserId(), GetIpAddress()), ct);
        return NoContent();
    }

    /// <summary>Who has expressed interest in the project (P10-D01: until now nobody on the staff side could see it).</summary>
    [HttpGet("projects/{id:guid}/interests")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInterests(Guid id, CancellationToken ct)
    {
        var result = await _sender.Send(new GetAdminInvestmentInterestsQuery(id, GetUserId(), GetIpAddress()), ct);
        return Ok(result);
    }

    [HttpPost("projects/{id:guid}/close")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Close(Guid id, CancellationToken ct)
    {
        await _sender.Send(new CloseInvestmentProjectCommand(id), ct);
        return NoContent();
    }

    // ── Financials / Risk ─────────────────────────────────────────

    [HttpPut("projects/{id:guid}/financials")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetFinancials(Guid id, [FromBody] SetInvestmentProjectFinancialsRequest request, CancellationToken ct)
    {
        await _sender.Send(
            new SetInvestmentProjectFinancialsCommand(
                id, request.PurchasePrice, request.RenovationCost, request.ConstructionCost, request.Taxes,
                request.NotaryCost, request.BrokerCost, request.FinancingCost, request.OperatingCost,
                request.ContingencyReserve, request.ExpectedRevenue, request.ExpectedProfit,
                GetUserId(), GetIpAddress()),
            ct);
        return NoContent();
    }

    [HttpPut("projects/{id:guid}/risk")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetRisk(Guid id, [FromBody] SetInvestmentProjectRiskRequest request, CancellationToken ct)
    {
        await _sender.Send(
            new SetInvestmentProjectRiskAssessmentCommand(
                id, request.RiskLevel, request.MarketRisk, request.LiquidityRisk, request.ProjectRisk,
                request.FinancingRisk, request.DeveloperRisk, request.RiskScore, request.RiskSummary,
                GetUserId(), GetIpAddress()),
            ct);
        return NoContent();
    }

    // ── Documents ─────────────────────────────────────────────────

    [HttpGet("projects/{id:guid}/documents")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAllDocuments(Guid id, CancellationToken ct)
    {
        var result = await _sender.Send(new GetAdminInvestmentDocumentsQuery(id), ct);
        return Ok(result);
    }

    [HttpPost("projects/{id:guid}/documents")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [RequestSizeLimit(20_000_000)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddDocument(
        Guid id,
        // No [FromForm] on the file: Swashbuckle throws "[FromForm] attribute used with IFormFile"
        // and fails the whole /swagger/v1/swagger.json document. IFormFile binds from
        // multipart/form-data without it (same as UsersController.UploadAvatar).
        IFormFile file,
        [FromForm] Domain.Investments.Enums.InvestmentDocumentType documentType,
        [FromForm] bool isPublic,
        CancellationToken ct)
    {
        var uploadFile = new InvestmentDocumentUploadFileDto(
            file.OpenReadStream(), file.FileName, file.ContentType, file.Length);

        var documentId = await _sender.Send(
            new AddInvestmentDocumentCommand(id, documentType, uploadFile, isPublic), ct);

        return StatusCode(StatusCodes.Status201Created, new { id = documentId });
    }

    [HttpDelete("projects/{id:guid}/documents/{documentId:guid}")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveDocument(Guid id, Guid documentId, CancellationToken ct)
    {
        await _sender.Send(new RemoveInvestmentDocumentCommand(id, documentId, GetUserId()), ct);
        return NoContent();
    }

    [HttpPut("projects/{id:guid}/documents/{documentId:guid}/visibility")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetDocumentVisibility(
        Guid id, Guid documentId, [FromBody] SetInvestmentDocumentVisibilityRequest request, CancellationToken ct)
    {
        await _sender.Send(new SetInvestmentDocumentVisibilityCommand(id, documentId, request.IsPublic), ct);
        return NoContent();
    }

    // ── Updates ───────────────────────────────────────────────────

    [HttpPost("projects/{id:guid}/updates")]
    [RefusesConflict(CentralSubject.InvestmentProject, "id")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddUpdate(Guid id, [FromBody] AddInvestmentUpdateRequest request, CancellationToken ct)
    {
        var updateId = await _sender.Send(
            new AddInvestmentUpdateCommand(id, request.Title, request.Content, request.UpdateType, GetUserId()), ct);
        return StatusCode(StatusCodes.Status201Created, new { id = updateId });
    }

    private string? GetIpAddress() => HttpContext.Connection.RemoteIpAddress?.ToString();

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

public sealed record CreateInvestmentProjectRequest(
    Guid PropertyId,
    string Title,
    string Description,
    Domain.Investments.Enums.InvestmentProjectType ProjectType,
    string Currency,
    Guid? OfferingAgencyId = null);

public sealed record AssignInvestmentOfferingAgencyRequest(Guid AgencyId);

public sealed record VerifyInvestmentOwnershipRequest(string? Note);

public sealed record UpdateInvestmentProjectRequest(
    string Title,
    string? ShortDescription,
    string Description,
    Domain.Investments.Enums.InvestmentProjectType ProjectType,
    decimal TargetAmount,
    decimal MinimumInvestment,
    decimal? MaximumInvestment,
    string Currency,
    int InvestmentTermMonths,
    decimal ExpectedReturnMin,
    decimal ExpectedReturnMax,
    DateOnly? StartDate,
    DateOnly? EndDate,
    decimal RaisedAmount);

public sealed record RejectInvestmentProjectRequest(string Reason);

public sealed record UpdateInvestmentProgressRequest(decimal RaisedAmount);

public sealed record ScheduleInvestmentProjectRequest(DateTime? ScheduledPublishAt);

public sealed record SetInvestmentProjectFinancialsRequest(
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

public sealed record SetInvestmentProjectRiskRequest(
    Domain.Investments.Enums.InvestmentRiskLevel RiskLevel,
    Domain.Investments.Enums.InvestmentRiskLevel MarketRisk,
    Domain.Investments.Enums.InvestmentRiskLevel LiquidityRisk,
    Domain.Investments.Enums.InvestmentRiskLevel ProjectRisk,
    Domain.Investments.Enums.InvestmentRiskLevel FinancingRisk,
    Domain.Investments.Enums.InvestmentRiskLevel DeveloperRisk,
    int RiskScore,
    string RiskSummary);

public sealed record SetInvestmentDocumentVisibilityRequest(bool IsPublic);

public sealed record AddInvestmentUpdateRequest(
    string Title,
    string Content,
    Domain.Investments.Enums.InvestmentUpdateType UpdateType);
