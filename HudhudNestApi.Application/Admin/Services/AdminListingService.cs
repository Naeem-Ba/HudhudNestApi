using System.Text.Json;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Admin.DTOs;
using HudhudNestApi.Application.Admin.Interfaces;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Events;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Application.Common.Paging;

namespace HudhudNestApi.Application.Admin.Services;

/// <summary>
/// Admin-only listing actions — see IAdminListingService's doc comment. Mirrors
/// ConfirmFeaturedListingPaymentCommandHandler/ConfirmListingExtensionPaymentCommandHandler
/// structurally (begin tx, mutate the domain entity, save, commit) but grants for free
/// instead of settling a pre-existing fee, and — the explicit business rule this exists
/// for — never consults plan/quota. No advisory lock: same reasoning as those two handlers,
/// which don't take one either — a single-row domain mutation with no "count across rows"
/// race to close (unlike ListingQuotaLock's count-then-insert window).
/// </summary>
public sealed class AdminListingService : IAdminListingService
{
    private readonly IPropertyRepository _properties;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogService _auditLogs;
    private readonly IPublisher _publisher;
    private readonly INotificationService _notifications;
    private readonly ILogger<AdminListingService> _logger;

    public AdminListingService(
        IPropertyRepository properties,
        IUnitOfWork unitOfWork,
        IAuditLogService auditLogs,
        IPublisher publisher,
        INotificationService notifications,
        ILogger<AdminListingService> logger)
    {
        _properties = properties;
        _unitOfWork = unitOfWork;
        _auditLogs = auditLogs;
        _publisher = publisher;
        _notifications = notifications;
        _logger = logger;
    }

    public async Task<PagedResult<AdminPropertySummaryDto>> GetUserPropertiesAsync(
        Guid userId,
        int page,
        int pageSize,
        string? status,
        CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var all = await _properties.GetByOwnerAsync(userId, ct);

        IEnumerable<Property> filtered = all;
        if (!string.IsNullOrWhiteSpace(status)
            && Enum.TryParse<PropertyStatus>(status, ignoreCase: true, out var parsedStatus))
        {
            filtered = filtered.Where(p => p.Status == parsedStatus);
        }

        var ordered = filtered.OrderByDescending(p => p.CreatedAt).ToList();

        var items = ordered
            .SkipPage(page, pageSize)
            .Take(pageSize)
            .Select(ToSummary)
            .ToArray();

        return new PagedResult<AdminPropertySummaryDto>
        {
            Items = items,
            TotalCount = ordered.Count,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<AdminOperationResult> FeatureListingAsync(
        Guid propertyId,
        int days,
        string? reason,
        Guid performedByUserId,
        string? ipAddress,
        CancellationToken ct = default)
    {
        if (!IsValidDuration(days, out var durationError))
        {
            return AdminOperationResult.BadRequest(durationError);
        }

        var property = await _properties.GetByIdAsync(propertyId, ct);
        if (property is null)
        {
            return new AdminOperationResult { Succeeded = false, NotFound = true, Message = "Listing not found." };
        }

        var oldSnapshot = SnapshotListing(property);

        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            // Rejects an Expired listing on purpose (property.MarkFeatured's own guard) —
            // the admin must extend it first; this is not bypassed here, matching how
            // ConfirmFeaturedListingPaymentCommandHandler never bypasses it either.
            property.MarkFeatured(TimeSpan.FromDays(days), DateTime.UtcNow);

            _properties.Update(property);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(ct);
            throw;
        }

        await LogAsync(
            AuditActions.ListingFeaturedByAdmin,
            performedByUserId, ipAddress, property.OwnerId, propertyId, reason,
            oldSnapshot, SnapshotListing(property), ct);

        _logger.LogInformation(
            "Listing featured by admin. PropertyId={PropertyId}, Days={Days}, FeaturedUntil={FeaturedUntil}, By={By}",
            propertyId, days, property.FeaturedUntil, performedByUserId);

        return AdminOperationResult.Ok($"Listing featured until {property.FeaturedUntil:O}.");
    }

    public async Task<AdminOperationResult> UnfeatureListingAsync(
        Guid propertyId,
        string? reason,
        Guid performedByUserId,
        string? ipAddress,
        CancellationToken ct = default)
    {
        var property = await _properties.GetByIdAsync(propertyId, ct);
        if (property is null)
        {
            return new AdminOperationResult { Succeeded = false, NotFound = true, Message = "Listing not found." };
        }

        // Ending a placement that is not running is a no-op that would still write an audit row (QA Phase 13, P13-D08).
        if (!property.IsFeatured)
        {
            return AdminOperationResult.ConflictResult("This listing is not featured.");
        }

        var oldSnapshot = SnapshotListing(property);

        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            property.ClearFeatured();

            _properties.Update(property);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(ct);
            throw;
        }

        await LogAsync(
            AuditActions.ListingUnfeaturedByAdmin,
            performedByUserId, ipAddress, property.OwnerId, propertyId, reason,
            oldSnapshot, SnapshotListing(property), ct);

        _logger.LogInformation(
            "Listing unfeatured by admin. PropertyId={PropertyId}, By={By}",
            propertyId, performedByUserId);

        return AdminOperationResult.Ok("Listing unfeatured.");
    }

    public async Task<AdminOperationResult> ExtendListingAsync(
        Guid propertyId,
        int days,
        string? reason,
        Guid performedByUserId,
        string? ipAddress,
        CancellationToken ct = default)
    {
        if (!IsValidDuration(days, out var durationError))
        {
            return AdminOperationResult.BadRequest(durationError);
        }

        var property = await _properties.GetByIdAsync(propertyId, ct);
        if (property is null)
        {
            return new AdminOperationResult { Succeeded = false, NotFound = true, Message = "Listing not found." };
        }

        var oldSnapshot = SnapshotListing(property);

        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            // Deliberately no plan/quota check — an admin may extend a listing even for a
            // free-plan owner (explicit business rule; ExtendPublication never consulted
            // quota to begin with, quota only ever gates *creating* a new listing).
            property.ExtendPublication(TimeSpan.FromDays(days), DateTime.UtcNow);

            _properties.Update(property);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(ct);
            throw;
        }

        await LogAsync(
            AuditActions.ListingExtendedByAdmin,
            performedByUserId, ipAddress, property.OwnerId, propertyId, reason,
            oldSnapshot, SnapshotListing(property), ct);

        _logger.LogInformation(
            "Listing extended by admin. PropertyId={PropertyId}, Days={Days}, NewExpiresAt={ExpiresAt}, By={By}",
            propertyId, days, property.ExpiresAt, performedByUserId);

        // Same "listing is live again" moment as a paid extension (ExtendPublication always
        // republishes) — best-effort, must never turn a successfully granted admin extension
        // into a failed request.
        try
        {
            await _publisher.Publish(
                new PropertyPublishedEvent(property.Id, property.PublishedAt ?? DateTime.UtcNow, property.OwnerId),
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish PropertyPublishedEvent after an admin listing extension. PropertyId={PropertyId}", propertyId);
        }

        return AdminOperationResult.Ok($"Listing extended to {property.ExpiresAt:O}.");
    }

    public async Task<AdminOperationResult> TakeDownListingAsync(
        Guid propertyId,
        string? reason,
        Guid performedByUserId,
        string? ipAddress,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return AdminOperationResult.BadRequest("A reason is required to take a listing down.");

        reason = reason.Trim();
        if (reason.Length > Property.MaxTakeDownReasonLength)
            return AdminOperationResult.BadRequest(
                $"The reason must be at most {Property.MaxTakeDownReasonLength} characters.");

        var property = await _properties.GetByIdAsync(propertyId, ct);
        if (property is null)
            return AdminOperationResult.NotFoundResult("Listing not found.");

        if (property.IsTakenDown)
            return AdminOperationResult.ConflictResult("Listing is already taken down.");

        var oldSnapshot = SnapshotListing(property);

        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            property.TakeDown(performedByUserId, reason);

            _properties.Update(property);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(ct);
            throw;
        }

        await LogAsync(
            AuditActions.ListingTakenDownByAdmin,
            performedByUserId, ipAddress, property.OwnerId, propertyId, reason,
            oldSnapshot, SnapshotListing(property), ct);

        _logger.LogInformation(
            "Listing taken down by admin. PropertyId={PropertyId}, By={By}", propertyId, performedByUserId);

        // The take-down is committed; telling the owner is best-effort.
        await TryNotifyOwnerAsync(property, NotificationType.ListingTakenDown, NotificationText.FromLiteral(reason), ct);

        return AdminOperationResult.Ok("Listing taken down.");
    }

    public async Task<AdminOperationResult> RestoreListingAsync(
        Guid propertyId,
        string? reason,
        Guid performedByUserId,
        string? ipAddress,
        CancellationToken ct = default)
    {
        var property = await _properties.GetByIdAsync(propertyId, ct);
        if (property is null)
            return AdminOperationResult.NotFoundResult("Listing not found.");

        if (!property.IsTakenDown)
            return AdminOperationResult.ConflictResult("Listing is not taken down.");

        var oldSnapshot = SnapshotListing(property);

        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            property.RestoreFromTakeDown();

            _properties.Update(property);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(ct);
            throw;
        }

        await LogAsync(
            AuditActions.ListingRestoredByAdmin,
            performedByUserId, ipAddress, property.OwnerId, propertyId, reason,
            oldSnapshot, SnapshotListing(property), ct);

        _logger.LogInformation(
            "Listing restored by admin. PropertyId={PropertyId}, By={By}", propertyId, performedByUserId);

        await TryNotifyOwnerAsync(property, NotificationType.ListingRestored, NotificationText.Empty, ct);

        return AdminOperationResult.Ok("Listing restored.");
    }

    private async Task TryNotifyOwnerAsync(
        Property property, NotificationType type, NotificationText detail, CancellationToken ct)
    {
        try
        {
            await _notifications.NotifyPropertyUpdateAsync(
                property.OwnerId, property.Id, property.Title, type, detail, relatedEntityId: null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to notify the owner about an admin listing action. PropertyId={PropertyId}", property.Id);
        }
    }

    private static bool IsValidDuration(int days, out string error)
    {
        if (days < ListingLifecyclePolicy.MinAdminGrantDays
            || days > ListingLifecyclePolicy.MaxAdminGrantDays)
        {
            error =
                $"Duration must be between {ListingLifecyclePolicy.MinAdminGrantDays} " +
                $"and {ListingLifecyclePolicy.MaxAdminGrantDays} days.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static AdminPropertySummaryDto ToSummary(Property p) => new()
    {
        Id = p.Id,
        Title = p.Title,
        Status = p.Status.ToString(),
        IsPublished = p.IsPublished,
        PublishedAt = p.PublishedAt,
        RenewedAt = p.RenewedAt,
        ExpiresAt = p.ExpiresAt,
        IsFeatured = p.IsFeatured,
        FeaturedUntil = p.FeaturedUntil,
        CreatedAt = p.CreatedAt,
        IsTakenDown = p.IsTakenDown,
        TakenDownAt = p.TakenDownAt,
        TakenDownReason = p.TakenDownReason
    };

    private static object SnapshotListing(Property p) => new
    {
        status = p.Status.ToString(),
        isPublished = p.IsPublished,
        expiresAt = p.ExpiresAt,
        isFeatured = p.IsFeatured,
        featuredUntil = p.FeaturedUntil,
        isTakenDown = p.IsTakenDown
    };

    private Task LogAsync(
        string action,
        Guid performedByUserId,
        string? ipAddress,
        Guid targetUserId,
        Guid propertyId,
        string? reason,
        object oldValue,
        object newValue,
        CancellationToken ct)
        => _auditLogs.LogAsync(
            userId: performedByUserId,
            action: action,
            ipAddress: ipAddress,
            oldValue: JsonSerializer.Serialize(new { targetUserId, propertyId, snapshot = oldValue }),
            newValue: JsonSerializer.Serialize(new
            {
                targetUserId,
                propertyId,
                snapshot = newValue,
                reason,
                timestamp = DateTime.UtcNow
            }),
            ct: ct);
}
