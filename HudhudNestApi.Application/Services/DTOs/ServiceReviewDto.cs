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
    double? ResponsivenessAverage);

public enum ServiceReviewSort
{
    Newest = 0,
    Highest = 1,
    Lowest = 2,
}

public sealed record ReportServiceReviewRequest(string? Reason);

public sealed record AdminServiceReviewReportDto(
    Guid Id,
    Guid ServiceReviewId,
    Guid ServiceRequestId,
    Guid ServiceProviderId,
    string ReporterName,
    string Reason,
    string Status,
    int ReviewRating,
    string? ReviewComment,
    bool ReviewHidden,
    DateTime CreatedAt,
    DateTime? ResolvedAt,
    string? ResolutionNote);
