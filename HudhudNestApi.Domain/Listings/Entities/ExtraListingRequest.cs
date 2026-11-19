using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Domain.Listings.Entities;

/// <summary>
/// An owner on the free plan who has reached the plan's active-listing limit asks to pay a small one-off fee to publish ONE more
/// listing. Same Pending-then-confirm shape as every other paid thing here (plan request, featured and extension fee): there is
/// no payment gateway, so the request grants nothing until an administrator confirms the money arrived (Approved). The permission
/// is spent when the owner creates the listing (Used), after which the listing follows the normal 30-day publication period.
/// </summary>
public sealed class ExtraListingRequest : BaseEntity
{
    private ExtraListingRequest() { }

    public Guid UserId { get; private set; }

    /// <summary>The fee in USD, frozen when the request is recorded.</summary>
    public decimal AmountUsd { get; private set; }

    public ExtraListingRequestStatus Status { get; private set; } = ExtraListingRequestStatus.Pending;

    /// <summary>The administrator who approved or rejected it. Null while Pending.</summary>
    public Guid? ResolvedByUserId { get; private set; }

    public DateTime? ResolvedAt { get; private set; }

    /// <summary>Why it was rejected, or a payment note on approval. Optional.</summary>
    public string? ResolutionNote { get; private set; }

    /// <summary>The listing that spent the permission. Null until Used.</summary>
    public Guid? UsedForPropertyId { get; private set; }

    public DateTime? UsedAt { get; private set; }

    public static ExtraListingRequest Create(Guid userId, decimal amountUsd, DateTime utcNow)
    {
        if (userId == Guid.Empty)
            throw new DomainException("User id is required.");

        if (amountUsd <= 0)
            throw new DomainException("The fee must be positive.");

        return new ExtraListingRequest
        {
            UserId = userId,
            AmountUsd = amountUsd,
            Status = ExtraListingRequestStatus.Pending,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public void Approve(Guid adminUserId, string? note, DateTime utcNow)
        => Resolve(ExtraListingRequestStatus.Approved, adminUserId, note, utcNow);

    public void Reject(Guid adminUserId, string? note, DateTime utcNow)
        => Resolve(ExtraListingRequestStatus.Rejected, adminUserId, note, utcNow);

    /// <summary>Spends an Approved permission on the listing it paid for.</summary>
    public void MarkUsed(Guid propertyId, DateTime utcNow)
    {
        if (Status != ExtraListingRequestStatus.Approved)
            throw new DomainException($"لا يمكن استخدام طلب حالته {Status}.");

        if (propertyId == Guid.Empty)
            throw new DomainException("Property id is required.");

        Status = ExtraListingRequestStatus.Used;
        UsedForPropertyId = propertyId;
        UsedAt = utcNow;
        UpdatedAt = utcNow;
    }

    private void Resolve(ExtraListingRequestStatus status, Guid adminUserId, string? note, DateTime utcNow)
    {
        if (Status != ExtraListingRequestStatus.Pending)
            throw new DomainException($"لا يمكن تغيير طلب حالته {Status}.");

        if (adminUserId == Guid.Empty)
            throw new DomainException("Resolving administrator id is required.");

        Status = status;
        ResolvedByUserId = adminUserId;
        ResolvedAt = utcNow;
        ResolutionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        UpdatedAt = utcNow;
    }
}
