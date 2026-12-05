using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;

namespace HudhudNestApi.Domain.Agencies.Founding;

/// <summary>
/// The conditions an office must meet before the badge can be granted: the office's existing approval
/// (administrative verification, never a plan or payment) and being an active office. Having a governorate is NOT a
/// condition: an unclassified office can be granted the badge and is reported as unclassified, never put in a
/// guessed governorate.
/// </summary>
public static class FoundingOfficeEligibility
{
    public const string NotActive = "AGENCY_NOT_ACTIVE";
    public const string NotVerified = "AGENCY_NOT_VERIFIED";

    /// <summary>The failed conditions as stable codes; empty = eligible.</summary>
    public static IReadOnlyList<string> Blockers(Agency agency)
    {
        var blockers = new List<string>();
        if (agency.IsDeleted || !agency.IsActive) blockers.Add(NotActive);
        if (agency.VerificationStatus != AgencyVerificationStatus.Verified) blockers.Add(NotVerified);
        return blockers;
    }
}
