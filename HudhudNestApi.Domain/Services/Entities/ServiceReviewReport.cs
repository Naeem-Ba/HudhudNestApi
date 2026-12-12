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
    public string Reason { get; private set; } = string.Empty;
    public ServiceReviewReportStatus Status { get; private set; } = ServiceReviewReportStatus.Open;
    public Guid? ResolvedByUserId { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public string? ResolutionNote { get; private set; }

    public static ServiceReviewReport Create(Guid serviceReviewId, Guid reporterId, string reason, DateTime utcNow)
    {
        if (serviceReviewId == Guid.Empty || reporterId == Guid.Empty)
            throw new DomainException("بيانات البلاغ غير مكتملة.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب البلاغ مطلوب.");

        return new ServiceReviewReport
        {
            ServiceReviewId = serviceReviewId,
            ReporterId = reporterId,
            Reason = reason.Trim(),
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
