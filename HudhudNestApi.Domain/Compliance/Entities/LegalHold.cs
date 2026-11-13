using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Compliance.Entities;

/// <summary>
/// A legal hold on one user account: while it is active, scheduled erasure of that account does not run (the
/// deletion request stays pending and executes on the next sweep after release). For a dispute, an authority's
/// preservation request, or a fraud investigation, where deleting the data would destroy evidence the operator is
/// obliged to keep (GDPR Art. 17(3)(e): establishment, exercise or defence of legal claims).
///
/// Never deleted, only released, so the record of who held what and why stays auditable. The reason is free text
/// for the operator; it must not contain more personal data than the case needs.
/// </summary>
public sealed class LegalHold
{
    public const int MaxReasonLength = 500;

    private LegalHold() { }

    public Guid Id { get; private set; }

    public Guid UserAccountId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public Guid PlacedByUserId { get; private set; }

    public DateTime PlacedAtUtc { get; private set; }

    public Guid? ReleasedByUserId { get; private set; }

    public DateTime? ReleasedAtUtc { get; private set; }

    public bool IsActive => ReleasedAtUtc is null;

    public static LegalHold Place(Guid userAccountId, string reason, Guid placedByUserId, DateTime nowUtc)
    {
        if (userAccountId == Guid.Empty)
            throw new DomainException("UserAccountId is required.");
        if (placedByUserId == Guid.Empty)
            throw new DomainException("PlacedByUserId is required.");
        var trimmed = (reason ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxReasonLength)
            throw new DomainException($"A reason of 1 to {MaxReasonLength} characters is required.");

        return new LegalHold
        {
            Id = Guid.NewGuid(),
            UserAccountId = userAccountId,
            Reason = trimmed,
            PlacedByUserId = placedByUserId,
            PlacedAtUtc = nowUtc
        };
    }

    /// <summary>Idempotent: releasing twice keeps the first release.</summary>
    public bool Release(Guid releasedByUserId, DateTime nowUtc)
    {
        if (!IsActive)
            return false;
        if (releasedByUserId == Guid.Empty)
            throw new DomainException("ReleasedByUserId is required.");

        ReleasedByUserId = releasedByUserId;
        ReleasedAtUtc = nowUtc;
        return true;
    }
}
