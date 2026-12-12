using MediatR;
using HudhudNestApi.Application.Services.DTOs;

namespace HudhudNestApi.Application.Services.Commands.AddServiceReview;

public sealed record AddServiceReviewCommand(
    Guid ServiceRequestId,
    Guid ReviewerId,
    int Rating,
    string? Comment,
    int? QualityRating = null,
    int? PunctualityRating = null,
    int? ProfessionalismRating = null,
    int? ValueRating = null,
    int? ResponsivenessRating = null) : IRequest<ServiceReviewDto>;
