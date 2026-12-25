using System.Text.Json;
using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Services.DTOs;
using HudhudNestApi.Application.Services.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Services.Entities;

namespace HudhudNestApi.Application.Services.Admin;

// Reached only through AdminServiceRequestsController ([Authorize(Roles = Admin)]); the admin id is the token's.

public sealed record SearchServiceReviewReportsQuery(string? Status, int Page, int PageSize)
    : IRequest<IReadOnlyList<AdminServiceReviewReportDto>>;

public sealed class SearchServiceReviewReportsQueryHandler
    : IRequestHandler<SearchServiceReviewReportsQuery, IReadOnlyList<AdminServiceReviewReportDto>>
{
    private readonly IServiceReviewReportRepository _reports;
    public SearchServiceReviewReportsQueryHandler(IServiceReviewReportRepository reports) => _reports = reports;

    public Task<IReadOnlyList<AdminServiceReviewReportDto>> Handle(SearchServiceReviewReportsQuery request, CancellationToken ct)
    {
        ServiceReviewReportStatus? status = Enum.TryParse<ServiceReviewReportStatus>(request.Status, true, out var parsed)
            ? parsed : null;
        return _reports.SearchAsync(status, Math.Max(request.Page, 1), Math.Clamp(request.PageSize, 1, 100), ct);
    }
}

/// <summary>Closes a report: leave the review visible (Dismiss) or hide it with a reason (Hide).</summary>
public sealed record ResolveServiceReviewReportCommand(
    Guid AdminUserId, Guid ReportId, bool HideReview, string? Note, string? IpAddress) : IRequest;

public sealed class ResolveServiceReviewReportCommandValidator : AbstractValidator<ResolveServiceReviewReportCommand>
{
    public ResolveServiceReviewReportCommandValidator()
    {
        RuleFor(x => x.Note).NotEmpty().WithMessage("سبب إخفاء التقييم مطلوب.").When(x => x.HideReview);
        RuleFor(x => x.Note).MaximumLength(300).When(x => x.Note is not null);
    }
}

public sealed class ResolveServiceReviewReportCommandHandler : IRequestHandler<ResolveServiceReviewReportCommand>
{
    private readonly IServiceReviewReportRepository _reports;
    private readonly IServiceReviewRepository _reviews;
    private readonly IServiceProviderRepository _providers;
    private readonly IAdministrativeDecisionRecorder _decisions;
    private readonly IAdministrativeDecisionEngine _engine;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public ResolveServiceReviewReportCommandHandler(
        IServiceReviewReportRepository reports, IServiceReviewRepository reviews, IServiceProviderRepository providers,
        IUnitOfWork uow, IAuditLogService audit, IAdministrativeDecisionRecorder decisions, IAdministrativeDecisionEngine engine)
    {
        _providers = providers;
        _decisions = decisions;
        _engine = engine;
        _reports = reports;
        _reviews = reviews;
        _uow = uow;
        _audit = audit;
    }

    public async Task Handle(ResolveServiceReviewReportCommand request, CancellationToken ct)
    {
        var report = await _reports.GetByIdAsync(request.ReportId, ct)
            ?? throw new NotFoundException("البلاغ غير موجود.");
        // Dismissing the report is a decision about the review as much as hiding it.
        await _engine.EnsureNoConflictAsync(AdministrativeResourceType.ServiceReview, report.ServiceReviewId, "reviews.hide", request.AdminUserId, ct);
        var review = await _reviews.GetByIdAsync(report.ServiceReviewId, ct)
            ?? throw new NotFoundException("التقييم غير موجود.");

        var now = DateTime.UtcNow;
        var wasHidden = review.IsHidden;
        if (request.HideReview && !review.IsHidden)
            review.Hide(request.Note!, now);
        if (review.IsHidden != wasHidden)
            ServiceReviewDecisions.Record(_decisions, await _providers.GetByIdAsync(review.ServiceProviderId, ct), review, wasHidden,
                request.Note, request.AdminUserId);

        report.Resolve(
            request.HideReview ? ServiceReviewReportStatus.ReviewHidden : ServiceReviewReportStatus.Dismissed,
            request.AdminUserId, request.Note, now);

        await _uow.SaveChangesAsync(ct);

        await _audit.LogAsync(
            request.AdminUserId,
            AuditActions.ServiceReviewReportResolvedByAdmin,
            request.IpAddress,
            JsonSerializer.Serialize(new { reportId = report.Id, reviewId = review.Id, hidden = wasHidden }, JsonSerializerOptions.Web),
            JsonSerializer.Serialize(new { reportId = report.Id, reviewId = review.Id, hidden = review.IsHidden, outcome = report.Status.ToString() }, JsonSerializerOptions.Web),
            ct);
    }
}
