using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Validation;
using HudhudNestApi.Application.Services.Interfaces;
using HudhudNestApi.Domain.Services.Entities;

namespace HudhudNestApi.Application.Services.Commands.ReportServiceReview;

/// <summary>
/// A signed-in user flags a visible review as abusive or false. It only queues the review for an admin: nothing
/// becomes hidden by reports alone, so reports cannot be used to remove a rating.
/// </summary>
public sealed record ReportServiceReviewCommand(Guid ReviewId, Guid ReporterId, ServiceReviewReportReason? Reason, string? Note) : IRequest<Guid>;

public sealed class ReportServiceReviewCommandValidator : AbstractValidator<ReportServiceReviewCommand>
{
    public ReportServiceReviewCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.ReporterId).NotEmpty();
        RuleFor(x => x.Reason).NotNull().WithMessage("سبب البلاغ مطلوب.")
            .IsInEnum().WithMessage("سبب البلاغ غير صالح.");
        RuleFor(x => x.Note).MaximumLength(500).NoNulCharacters();
        RuleFor(x => x.Note).NotEmpty().WithMessage("اكتب تفاصيل البلاغ عند اختيار «أخرى».")
            .When(x => x.Reason == ServiceReviewReportReason.Other);
    }
}

public sealed class ReportServiceReviewCommandHandler : IRequestHandler<ReportServiceReviewCommand, Guid>
{
    private readonly IServiceReviewRepository _reviews;
    private readonly IServiceReviewReportRepository _reports;
    private readonly IUnitOfWork _uow;

    public ReportServiceReviewCommandHandler(
        IServiceReviewRepository reviews, IServiceReviewReportRepository reports, IUnitOfWork uow)
    {
        _reviews = reviews;
        _reports = reports;
        _uow = uow;
    }

    public async Task<Guid> Handle(ReportServiceReviewCommand request, CancellationToken ct)
    {
        var review = await _reviews.GetByIdAsync(request.ReviewId, ct);

        // A hidden review is not public, so for a reporter it does not exist.
        if (review is null || review.IsHidden)
            throw new NotFoundException("التقييم غير موجود.");

        if (review.ReviewerId == request.ReporterId)
            throw new ConflictException("لا يمكنك الإبلاغ عن تقييمك أنت.");

        if (await _reports.ExistsAsync(review.Id, request.ReporterId, ct))
            throw new ConflictException("سبق أن أبلغت عن هذا التقييم.");

        var report = ServiceReviewReport.Create(review.Id, request.ReporterId, request.Reason!.Value, request.Note, DateTime.UtcNow);
        await _reports.AddAsync(report, ct);
        await _uow.SaveChangesAsync(ct);
        return report.Id;
    }
}
