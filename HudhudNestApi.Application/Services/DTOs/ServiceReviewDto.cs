namespace HudhudNestApi.Application.Services.DTOs;

public sealed record ServiceReviewDto(
    Guid Id,
    Guid ServiceRequestId,
    Guid ServiceProviderId,
    Guid ReviewerId,
    string ReviewerName,
    int Rating,
    string? Comment,
    DateTime CreatedAt,
    int? QualityRating = null,
    int? PunctualityRating = null,
    int? ProfessionalismRating = null,
    int? ValueRating = null,
    int? ResponsivenessRating = null);

/// <summary>
/// A provider's rating summary, computed from the visible reviews only (a hidden review counts nowhere).
/// <see cref="Distribution"/> has five entries: the number of reviews with 1, 2, 3, 4 and 5 stars. The criteria
/// averages are over the reviews that answered that criterion (null when none did) and are shown next to, never
/// mixed into, the overall average.
/// </summary>
public sealed record ServiceReviewSummaryDto(
    Guid ServiceProviderId,
    double? Average,
    int Count,
    IReadOnlyList<int> Distribution,
    double? QualityAverage,
    double? PunctualityAverage,
    double? ProfessionalismAverage,
    double? ValueAverage,
    double? ResponsivenessAverage,
    IReadOnlyList<ServiceCategoryRatingDto>? Categories = null);

/// <summary>
/// Reviews of one provider within one service category (maintenance, cleaning, ...). Reviews are grouped by the category of
/// the request they belong to, so a rating never leaks into another category. <see cref="Average"/> is null while the
/// category has fewer than <see cref="MinReviewsForAverage"/> visible reviews; the count is always shown.
/// </summary>
public sealed record ServiceCategoryRatingDto(string Category, int Count, double? Average)
{
    public const int MinReviewsForAverage = 3;
}

public enum ServiceReviewSort
{
    Newest = 0,
    Highest = 1,
    Lowest = 2,
}

public sealed record ReportServiceReviewRequest(HudhudNestApi.Domain.Services.Entities.ServiceReviewReportReason? Reason, string? Note);

public sealed record AdminServiceReviewReportDto(
    Guid Id,
    Guid ServiceReviewId,
    Guid ServiceRequestId,
    Guid ServiceProviderId,
    string ReporterName,
    string Reason,
    string? Note,
    string Status,
    int ReviewRating,
    string? ReviewComment,
    bool ReviewHidden,
    DateTime CreatedAt,
    DateTime? ResolvedAt,
    string? ResolutionNote);
