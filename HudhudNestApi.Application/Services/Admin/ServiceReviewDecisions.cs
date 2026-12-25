using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Services.Entities;

namespace HudhudNestApi.Application.Services.Admin;

/// <summary>
/// The decision row of the two older central ways to hide or show a review. A governorate reads it to know that a review
/// was hidden centrally, which it may not undo.
/// </summary>
internal static class ServiceReviewDecisions
{
    public static void Record(
        IAdministrativeDecisionRecorder decisions, ServiceProvider? provider, ServiceReview review, bool wasHidden, string? reason, Guid adminId)
    {
        var text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        decisions.Add(new DecisionEntry(
            review.IsHidden ? "reviews.hide" : "reviews.show", AdministrativeResourceType.ServiceReview, review.Id,
            provider?.HeadquartersGovernorateId, new { hidden = wasHidden }, new { hidden = review.IsHidden },
            text is null ? DecisionReasonCodes.NotProvided : DecisionReasonCodes.AdminAction, text), adminId);
    }
}
