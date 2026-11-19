using System.Text.Json;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Admin.DTOs;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Plans.Services;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Admin.Services;

/// <summary>
/// The administrator's decision on an owner's "pay for one more listing" request. Approving grants one unspent permission
/// (spent by CreatePropertyCommandHandler); rejecting grants nothing. Only a Pending request can be decided, so a replayed
/// approval can never grant a second permission for one payment.
/// </summary>
public sealed class AdminExtraListingService
{
    private readonly IExtraListingRequestRepository _requests;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogService _auditLogs;
    private readonly BillingNotifier _billing;
    private readonly ILogger<AdminExtraListingService> _logger;

    public AdminExtraListingService(
        IExtraListingRequestRepository requests,
        IUnitOfWork unitOfWork,
        IAuditLogService auditLogs,
        BillingNotifier billing,
        ILogger<AdminExtraListingService> logger)
    {
        _requests = requests;
        _unitOfWork = unitOfWork;
        _auditLogs = auditLogs;
        _billing = billing;
        _logger = logger;
    }

    public Task<AdminOperationResult> ApproveAsync(Guid requestId, string? note, Guid adminId, string? ip, CancellationToken ct = default)
        => DecideAsync(requestId, approve: true, note, adminId, ip, ct);

    public Task<AdminOperationResult> RejectAsync(Guid requestId, string? reason, Guid adminId, string? ip, CancellationToken ct = default)
        => DecideAsync(requestId, approve: false, reason, adminId, ip, ct);

    private async Task<AdminOperationResult> DecideAsync(
        Guid requestId, bool approve, string? note, Guid adminId, string? ip, CancellationToken ct)
    {
        var request = await _requests.GetByIdAsync(requestId, ct);
        if (request is null)
            return AdminOperationResult.NotFoundResult("Request was not found.");

        if (request.Status != ExtraListingRequestStatus.Pending)
            return AdminOperationResult.ConflictResult($"This request is already {request.Status}.");

        var now = DateTime.UtcNow;
        try
        {
            if (approve) request.Approve(adminId, note, now);
            else request.Reject(adminId, note, now);
        }
        catch (DomainException ex)
        {
            return AdminOperationResult.ConflictResult(ex.Message);
        }

        await _unitOfWork.SaveChangesAsync(ct);

        await _auditLogs.LogAsync(
            userId: adminId,
            action: approve ? AuditActions.ExtraListingRequestApprovedByAdmin : AuditActions.ExtraListingRequestRejectedByAdmin,
            ipAddress: ip,
            oldValue: JsonSerializer.Serialize(new
            {
                requestId = request.Id,
                ownerId = request.UserId,
                status = nameof(ExtraListingRequestStatus.Pending)
            }),
            newValue: JsonSerializer.Serialize(new
            {
                requestId = request.Id,
                status = request.Status.ToString(),
                note,
                timestamp = now
            }),
            ct: ct);

        _logger.LogInformation(
            "Extra-listing request {Decision}. RequestId={RequestId}, OwnerId={OwnerId}, By={By}",
            approve ? "approved" : "rejected", request.Id, request.UserId, adminId);

        if (approve) await _billing.ExtraListingApprovedAsync(request.UserId, request.Id, ct);
        else await _billing.ExtraListingRejectedAsync(request.UserId, request.Id, note, ct);

        return AdminOperationResult.Ok(approve ? "Extra listing approved." : "Extra listing request rejected.");
    }
}
