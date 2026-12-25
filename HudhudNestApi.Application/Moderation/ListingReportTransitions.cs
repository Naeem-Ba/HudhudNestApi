using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Moderation.Entities;
using HudhudNestApi.Domain.Moderation.Enums;

namespace HudhudNestApi.Application.Moderation;

public enum ListingReportTransition
{
    StartReview = 1,
    RequestInfo = 2,
    MarkActionRequired = 3,
    Close = 4,
    Reopen = 5,
}

public sealed record ListingReportTransitionInput(ListingReportTransition Transition, string? Text, ListingReportOutcome? Outcome);

/// <summary>
/// The decisions that move a report from one status to another. Shared by the central report page and by regional
/// administration, so both follow the same rules and write the same timeline. Changes tracked objects only; the caller
/// owns the transaction and saves.
/// </summary>
public sealed class ListingReportTransitions
{
    private readonly IListingReportRepository _reports;

    public ListingReportTransitions(IListingReportRepository reports) => _reports = reports;

    public static string ActionName(ListingReportTransition transition) => transition switch
    {
        ListingReportTransition.StartReview => "reports.start",
        ListingReportTransition.RequestInfo => "reports.request_info",
        ListingReportTransition.MarkActionRequired => "reports.action_required",
        ListingReportTransition.Close => "reports.close",
        _ => "reports.reopen",
    };

    /// <returns>The timeline row, not yet added.</returns>
    public async Task<ListingReportEvent> ApplyAsync(
        ListingReport report, ListingReportTransitionInput input, Guid actorId, DateTime now, CancellationToken ct)
    {
        var fromStatus = report.Status.ToString();
        ListingReportEvent Changed(ListingReportEventType type, string to, bool isInternal = true) =>
            ListingReportEvent.Record(report.Id, actorId, type, isInternal, now, note: input.Text, fromValue: fromStatus, toValue: to);

        switch (input.Transition)
        {
            case ListingReportTransition.StartReview:
                report.StartReview(now);
                // Taking a report into review without an owner makes the reviewer its owner.
                if (report.AssignedAdminId is null)
                    report.Assign(actorId, now);
                return Changed(ListingReportEventType.StatusChanged, report.Status.ToString());

            case ListingReportTransition.RequestInfo:
                report.RequestInfo(input.Text!, now);
                // Not internal: this question is what the reporter is asked to answer.
                return Changed(ListingReportEventType.InfoRequested, report.Status.ToString(), isInternal: false);

            case ListingReportTransition.MarkActionRequired:
                report.MarkActionRequired(now);
                return Changed(ListingReportEventType.StatusChanged, report.Status.ToString());

            case ListingReportTransition.Close:
                var outcome = input.Outcome ?? throw new DomainException("نتيجة المعالجة غير صالحة.");
                if (outcome == ListingReportOutcome.ListingTakenDown)
                {
                    // "Taken down" must be true, not just typed: the listing has to be off the site.
                    var listing = await _reports.GetListingSnapshotAsync(report.ListingKind, report.ListingId, now, ct);
                    if (listing is not null && !listing.IsTakenDown && !listing.IsDeleted)
                        throw new ConflictException(
                            "الإعلان ما زال منشورًا. أوقف الإعلان أولًا ثم أغلق البلاغ بهذه النتيجة.",
                            ListingReportErrorCodes.ListingNotTakenDown);
                }

                report.Close(outcome, input.Text!, actorId, now);
                return Changed(ListingReportEventType.Closed, $"{report.Status}:{outcome}");

            case ListingReportTransition.Reopen:
                report.Reopen(now);
                return Changed(ListingReportEventType.Reopened, report.Status.ToString());

            default:
                throw new DomainException("إجراء غير معروف.");
        }
    }
}
