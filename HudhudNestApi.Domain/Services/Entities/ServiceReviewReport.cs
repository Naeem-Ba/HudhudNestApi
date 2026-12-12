using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Services.Entities;

public enum ServiceReviewReportStatus
{
    Open = 0,
    /// <summary>An admin looked at it and left the review visible.</summary>
    Dismissed = 1,
    /// <summary>An admin looked at it and hid the review.</summary>
    ReviewHidden = 2,
}

/// <summary>Why a review was reported: a fixed list so the admin queue can be sorted and counted. The free-text note is optional.</summary>
public enum ServiceReviewReportReason
{
    Abusive = 0,
    /// <summary>Not a real customer, or describes something that did not happen.</summary>
    FalseOrNotACustomer = 1,
    Spam = 2,
    PersonalInformation = 3,
    /// <summary>Anything else; a note is then required.</summary>
    Other = 4,
}

/// <summary>
/// "This review is abusive or false", filed by a signed-in user (usually the reviewed provider). Filing a report
/// changes nothing public: only an admin hides a review, with a reason and an audit entry. One report per
/// reporter per review (unique index), so a report cannot be used to flood the queue.
/// </summary>
public sealed class ServiceReviewReport : BaseEntity
{
    private ServiceReviewReport() { }

    public Guid ServiceReviewId { get; private set; }
    public Guid ReporterId { get; private set; }
    public ServiceReviewReportReason Reason { get; private set; }
    /// <summary>Optional detail from the reporter (required only for <see cref="ServiceReviewReportReason.Other"/>).</summary>
    public string? Note { get; private set; }
    public ServiceReviewReportStatus Status { get; private set; } = ServiceReviewReportStatus.Open;
    public Guid? ResolvedByUserId { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public string? ResolutionNote { get; private set; }

    public static ServiceReviewReport Create(
        Guid serviceReviewId, Guid reporterId, ServiceReviewReportReason reason, string? note, DateTime utcNow)
    {
        if (serviceReviewId == Guid.Empty || reporterId == Guid.Empty)
            throw new DomainException("بيانات البلاغ غير مكتملة.");
        if (!Enum.IsDefined(reason))
            throw new DomainException("سبب البلاغ غير صالح.");
        if (reason == ServiceReviewReportReason.Other && string.IsNullOrWhiteSpace(note))
            throw new DomainException("اكتب تفاصيل البلاغ عند اختيار «أخرى».");

        return new ServiceReviewReport
        {
            ServiceReviewId = serviceReviewId,
            ReporterId = reporterId,
            Reason = reason,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public void Resolve(ServiceReviewReportStatus outcome, Guid adminUserId, string? note, DateTime utcNow)
    {
        if (Status != ServiceReviewReportStatus.Open)
            throw new DomainException("تمت معالجة هذا البلاغ مسبقاً.");
        if (outcome == ServiceReviewReportStatus.Open)
            throw new DomainException("نتيجة المعالجة غير صالحة.");

        Status = outcome;
        ResolvedByUserId = adminUserId;
        ResolvedAt = utcNow;
        ResolutionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        UpdatedAt = utcNow;
    }
}
