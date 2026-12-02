using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.Commands.SubmitInvestmentProjectForReview;

public sealed class SubmitInvestmentProjectForReviewCommandHandler
    : IRequestHandler<SubmitInvestmentProjectForReviewCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IUnitOfWork _uow;

    public SubmitInvestmentProjectForReviewCommandHandler(IInvestmentProjectRepository projects, IUnitOfWork uow)
    {
        _projects = projects;
        _uow = uow;
    }

    public async Task Handle(SubmitInvestmentProjectForReviewCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.Id} was not found.");

        // INV-04: a rejected project can be sent back for review; not while another one on the same property is live.
        if (project.Status == InvestmentProjectStatus.Rejected
            && await _projects.HasOtherOpenProjectForPropertyAsync(project.PropertyId, project.Id, ct))
            throw new ConflictException("يوجد مشروع استثماري مفتوح آخر لهذا العقار؛ لا يمكن إعادة هذا المشروع للمراجعة قبل إغلاقه أو رفضه.");

        project.SubmitForReview();
        await _uow.SaveChangesAsync(ct);
    }
}
