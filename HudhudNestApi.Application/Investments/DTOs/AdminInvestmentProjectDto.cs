using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.DTOs;

/// <summary>Admin/staff list row — includes Status across every lifecycle state (public list
/// only ever returns Published projects).</summary>
public sealed record AdminInvestmentProjectListDto(
    Guid Id,
    string Title,
    InvestmentProjectStatus Status,
    InvestmentProjectType ProjectType,
    Guid OwnerUserId,
    decimal TargetAmount,
    decimal RaisedAmount,
    DateTime CreatedAt,
    DateTime? PublishedAt,
    int ActiveInterestCount,
    Guid? OfferingAgencyId = null,
    string? OfferingAgencyName = null,
    bool IsOwnershipVerified = false);

/// <summary>One person who expressed interest in a project (staff view, P10-D01). An expression of interest is not
/// an investment: it carries no amount and no commitment.</summary>
public sealed record AdminInvestmentInterestDto(
    Guid Id,
    Guid UserId,
    string UserName,
    string? Email,
    string? PhoneNumber,
    InvestmentInterestStatus Status,
    DateTime CreatedAt,
    DateTime UpdatedAt);

/// <summary>Full staff review view of one project — includes internal-only fields (rejection
/// reason, readiness checklist) that never appear in the public DTO.</summary>
public sealed record InvestmentProjectReviewDto(
    InvestmentProjectDetailsDto Project,
    string? RejectionReason,
    InvestmentFinancialSummaryDto? Financials,
    InvestmentRiskDto? Risk,
    int PublicDocumentCount,
    InvestmentProjectPublishReadinessDto Readiness,
    InvestmentOfferingReviewDto? Offering = null);

/// <summary>What the administrator needs to check an offering: the office (with its administrative verification
/// state, as already recorded by the offices directory), the ownership verification of this project, and who
/// created it (the separation-of-duties rule keeps the creator from approving or publishing it).</summary>
public sealed record InvestmentOfferingReviewDto(
    Guid AgencyId,
    string Name,
    string Slug,
    string VerificationStatus,
    string? LicenseNumber,
    string? ContactEmail,
    string? ContactPhone,
    string? City,
    bool OfficeIsActive,
    bool OwnershipVerified,
    DateTime? OwnershipVerifiedAt,
    Guid? OwnershipVerifiedByUserId,
    string? OwnershipVerificationNote,
    Guid CreatorUserId);

/// <summary>Explicit checklist mirroring the Publish-readiness rules in Phase 1 spec §17 — lets
/// the admin UI show exactly what is missing before a project can be published.</summary>
public sealed record InvestmentProjectPublishReadinessDto(
    bool HasTitleAndDescription,
    bool HasFinancials,
    bool HasRiskAssessment,
    bool HasRequiredDocuments,
    bool IsReady);
