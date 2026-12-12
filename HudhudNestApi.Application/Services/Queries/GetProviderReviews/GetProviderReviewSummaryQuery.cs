using MediatR;
using HudhudNestApi.Application.Services.DTOs;
using HudhudNestApi.Application.Services.Interfaces;

namespace HudhudNestApi.Application.Services.Queries.GetProviderReviews;

/// <summary>Public: the average, count, star distribution and criteria averages of one provider's visible reviews.</summary>
public sealed record GetProviderReviewSummaryQuery(Guid ServiceProviderId) : IRequest<ServiceReviewSummaryDto>;

public sealed class GetProviderReviewSummaryQueryHandler
    : IRequestHandler<GetProviderReviewSummaryQuery, ServiceReviewSummaryDto>
{
    private readonly IServiceReviewRepository _reviews;
    public GetProviderReviewSummaryQueryHandler(IServiceReviewRepository reviews) => _reviews = reviews;

    public Task<ServiceReviewSummaryDto> Handle(GetProviderReviewSummaryQuery request, CancellationToken ct)
        => _reviews.GetSummaryAsync(request.ServiceProviderId, ct);
}
