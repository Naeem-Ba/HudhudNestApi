using HudhudNestApi.Application.Administration;
using HudhudNestApi.Security.RegionalAdministration;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Services.Commands.AcceptServiceRequest;
using HudhudNestApi.Application.Services.Commands.AddServiceReview;
using HudhudNestApi.Application.Services.Commands.CancelServiceRequest;
using HudhudNestApi.Application.Services.Commands.CompleteServiceRequest;
using HudhudNestApi.Application.Services.Commands.CreateServiceRequest;
using HudhudNestApi.Application.Services.Commands.ServiceConversation;
using HudhudNestApi.Application.Services.Commands.RejectServiceRequest;
using HudhudNestApi.Application.Services.Commands.ServiceOutcome;
using HudhudNestApi.Application.Services.Commands.ScheduleServiceRequest;
using HudhudNestApi.Application.Services.Commands.StartServiceRequest;
using HudhudNestApi.Application.Services.Commands.UploadServiceRequestDocument;
using HudhudNestApi.Application.Services.DTOs;
using HudhudNestApi.Application.Services.Queries.GetMyServiceRequests;
using HudhudNestApi.Application.Services.Queries.GetProviderServiceRequests;
using HudhudNestApi.Application.Services.Queries.GetServiceRequestById;
using HudhudNestApi.Application.Services.Queries.GetServiceRequestDocuments;
using HudhudNestApi.Application.Services.Queries.GetServiceRequestStatusHistory;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class ServiceRequestsController : ControllerBase
{
    private const long MaxDocumentSize = 5_000_000;

    private readonly ISender _mediator;

    public ServiceRequestsController(ISender mediator) => _mediator = mediator;

    [HttpGet("mine")]
    [ProducesResponseType(typeof(IReadOnlyList<ServiceRequestDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine([FromQuery] ServiceRequestStatus? status, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetMyServiceRequestsQuery(GetUserId(), status), ct);
        return Ok(result);
    }

    /// <summary>Provider inbox — ActorUserId is resolved to a ServiceProvider server-side.</summary>
    [HttpGet("provider-inbox")]
    [ProducesResponseType(typeof(IReadOnlyList<ServiceRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProviderInbox([FromQuery] ServiceRequestStatus? status, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetProviderServiceRequestsQuery(GetUserId(), status), ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetServiceRequestByIdQuery(id, GetUserId(), IsAdmin()), ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}/history")]
    [ProducesResponseType(typeof(IReadOnlyList<ServiceRequestStatusHistoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetHistory(Guid id, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetServiceRequestStatusHistoryQuery(id, GetUserId(), IsAdmin()), ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}/documents")]
    [ProducesResponseType(typeof(IReadOnlyList<ServiceRequestDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDocuments(Guid id, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetServiceRequestDocumentsQuery(id, GetUserId(), IsAdmin()), ct);
        return Ok(result);
    }

    [HttpPost("{id:guid}/documents")]
    [RequestSizeLimit(MaxDocumentSize)]
    [EnableRateLimiting("service-request-documents")]
    [ProducesResponseType(typeof(ServiceRequestDocumentDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> UploadDocument(Guid id, IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();

        var result = await _mediator.Send(
            new UploadServiceRequestDocumentCommand(
                id, GetUserId(), stream, file.FileName, file.ContentType, file.Length),
            ct);

        return CreatedAtAction(nameof(GetDocuments), new { id }, result);
    }

    [HttpPost]
    [EnableRateLimiting("service-requests")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateServiceRequestRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new CreateServiceRequestCommand(dto.PropertyId, GetUserId(), dto.ServiceOfferingId, dto.RequesterNote, dto.Intent),
            ct);

        return CreatedAtAction(nameof(GetById), new { id = result.Id }, result);
    }

    /// <summary>The conversation between the customer and the provider (and, read-only, an admin).</summary>
    [HttpGet("{id:guid}/messages")]
    [ProducesResponseType(typeof(IReadOnlyList<ServiceRequestMessageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMessages(Guid id, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetServiceRequestMessagesQuery(id, GetUserId(), IsAdmin()), ct);
        return Ok(result);
    }

    [HttpPost("{id:guid}/messages")]
    [EnableRateLimiting("service-messages")]
    [ProducesResponseType(typeof(ServiceRequestMessageDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SendMessage(Guid id, [FromBody] SendServiceRequestMessageRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(new SendServiceRequestMessageCommand(id, GetUserId(), dto.Body), ct);
        return CreatedAtAction(nameof(GetMessages), new { id }, result);
    }

    /// <summary>Marks the other side's messages as read (called when the thread is opened).</summary>
    [HttpPut("{id:guid}/messages/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkMessagesRead(Guid id, CancellationToken ct)
    {
        await _mediator.Send(new MarkServiceRequestMessagesReadCommand(id, GetUserId()), ct);
        return NoContent();
    }

    /// <summary>The customer turns the conversation into a request. Only then is it a request.</summary>
    [HttpPut("{id:guid}/confirm")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken ct)
    {
        var result = await _mediator.Send(new ConfirmServiceRequestCommand(id, GetUserId()), ct);
        return Ok(result);
    }

    [HttpPut("{id:guid}/accept")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Accept(Guid id, [FromBody] AcceptServiceRequestRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new AcceptServiceRequestCommand(id, GetUserId(), dto.QuotedPrice, dto.QuotedPriceCurrencyId, dto.ProviderNote),
            ct);

        return Ok(result);
    }

    [HttpPut("{id:guid}/reject")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectServiceRequestRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(new RejectServiceRequestCommand(id, GetUserId(), dto.Reason, dto.ReasonCode), ct);
        return Ok(result);
    }

    [HttpPut("{id:guid}/schedule")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Schedule(Guid id, [FromBody] ScheduleServiceRequestRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(new ScheduleServiceRequestCommand(id, GetUserId(), dto.ScheduledAt), ct);
        return Ok(result);
    }

    [HttpPut("{id:guid}/start")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Start(Guid id, CancellationToken ct)
    {
        var result = await _mediator.Send(new StartServiceRequestCommand(id, GetUserId()), ct);
        return Ok(result);
    }

    [HttpPut("{id:guid}/complete")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Complete(Guid id, [FromBody] CompleteServiceRequestRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new CompleteServiceRequestCommand(id, GetUserId(), dto.FinalPrice, dto.FinalPriceCurrencyId), ct);

        return Ok(result);
    }

    /// <summary>The provider closes an accepted request as not delivered, with a reason from the list.</summary>
    [HttpPut("{id:guid}/not-completed")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> NotCompleted(Guid id, [FromBody] NotCompletedServiceRequestRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new MarkServiceRequestNotCompletedCommand(id, GetUserId(), dto.Reason, dto.Note), ct);

        return Ok(result);
    }

    /// <summary>The requester answers "is the provider's outcome right?" and gives their own reason.</summary>
    [HttpPut("{id:guid}/feedback")]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Feedback(Guid id, [FromBody] ServiceRequestFeedbackRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new SubmitServiceRequestFeedbackCommand(id, GetUserId(), dto.Answer, dto.Reason, dto.Note), ct);

        return Ok(result);
    }

    [HttpPut("{id:guid}/cancel")]
    [RefusesConflict(CentralSubject.ServiceRequest, "id", OwnerEndpoint = true)]
    [ProducesResponseType(typeof(ServiceRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] CancelServiceRequestRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new CancelServiceRequestCommand(id, GetUserId(), IsAdmin(), dto.Reason, dto.RequesterReason), ct);

        return Ok(result);
    }

    /// <summary>Verified service review — see AddServiceReviewCommandHandler's gating.</summary>
    [HttpPost("{id:guid}/review")]
    [EnableRateLimiting("reviews")]
    [ProducesResponseType(typeof(ServiceReviewDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddReview(Guid id, [FromBody] AddServiceReviewRequest dto, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new AddServiceReviewCommand(
                id, GetUserId(), dto.Rating, dto.Comment,
                dto.QualityRating, dto.PunctualityRating, dto.ProfessionalismRating, dto.ValueRating, dto.ResponsivenessRating), ct);

        return CreatedAtAction(nameof(GetById), new { id }, result);
    }

    private bool IsAdmin() => User.IsInRole(RoleNames.Admin);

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

/// <param name="PropertyId">The property the service is for.</param>
/// <param name="ServiceOfferingId">The offering the customer is asking about.</param>
/// <param name="RequesterNote">The first message of the conversation (required when <paramref name="Intent"/> is sent).</param>
/// <param name="Intent">Which button opened it. Absent means an app from before the conversation stage.</param>
public sealed record CreateServiceRequestRequest(
    Guid PropertyId, Guid ServiceOfferingId, string? RequesterNote, ServiceRequestIntent? Intent = null);

public sealed record SendServiceRequestMessageRequest(string Body);

public sealed record AcceptServiceRequestRequest(
    decimal? QuotedPrice, int? QuotedPriceCurrencyId, string? ProviderNote);

public sealed record RejectServiceRequestRequest(string Reason, ServiceOutcomeReason? ReasonCode = null);

public sealed record ScheduleServiceRequestRequest(DateTime ScheduledAt);

public sealed record CompleteServiceRequestRequest(decimal? FinalPrice, int? FinalPriceCurrencyId);

public sealed record CancelServiceRequestRequest(string? Reason, ServiceRequesterReason? RequesterReason = null);

public sealed record AddServiceReviewRequest(
    int Rating,
    string? Comment,
    int? QualityRating = null,
    int? PunctualityRating = null,
    int? ProfessionalismRating = null,
    int? ValueRating = null,
    int? ResponsivenessRating = null);

public sealed record NotCompletedServiceRequestRequest(ServiceOutcomeReason Reason, string? Note);

public sealed record ServiceRequestFeedbackRequest(
    ServiceRequesterAnswer Answer, ServiceRequesterReason? Reason, string? Note);
