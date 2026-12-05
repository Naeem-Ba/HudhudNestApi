using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Agencies.Entities;

/// <summary>
/// An administrator's guidance for how many Founding Offices a governorate should have. ADVISORY ONLY: it never
/// limits a grant. Going past it shows a notice to the administrator and nothing more, and having no target does not
/// stop anyone from being granted. One row per governorate; cancelling a target clears <see cref="TargetCount"/>
/// (the row stays so the audit trail has something to point at).
/// </summary>
public sealed class FoundingOfficeRegionalTarget : BaseEntity
{
    public const int MaxTarget = 10_000;

    private FoundingOfficeRegionalTarget() { }

    public int GovernorateId { get; private set; }

    /// <summary>Null = no target.</summary>
    public int? TargetCount { get; private set; }

    public Guid UpdatedByUserId { get; private set; }

    public static FoundingOfficeRegionalTarget Create(int governorateId, int? targetCount, Guid adminUserId, DateTime utcNow)
    {
        var target = new FoundingOfficeRegionalTarget
        {
            GovernorateId = governorateId,
            CreatedAt = utcNow,
        };
        target.Set(targetCount, adminUserId, utcNow);
        return target;
    }

    public void Set(int? targetCount, Guid adminUserId, DateTime utcNow)
    {
        if (adminUserId == Guid.Empty)
            throw new DomainException("معرّف المسؤول مطلوب.");
        if (targetCount is < 1 or > MaxTarget)
            throw new DomainException($"العدد المستهدف يجب أن يكون بين 1 و{MaxTarget}.");

        TargetCount = targetCount;
        UpdatedByUserId = adminUserId;
        UpdatedAt = utcNow;
    }
}
