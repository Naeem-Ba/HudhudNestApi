using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.DTOs;

/// <summary>One row of an office's own investment projects.</summary>
public sealed record AgencyInvestmentListDto(
    Guid Id,
    Guid PropertyId,
    string PropertyTitle,
    string Title,
    InvestmentProjectStatus Status,
    InvestmentProjectType ProjectType,
    decimal TargetAmount,
    string Currency,
    DateTime CreatedAt,
    DateTime? PublishedAt,
    string? RejectionReason,
    bool IsOwnershipVerified,
    bool CanEdit);

/// <summary>What the office may submit: the project is still its to edit, the office is administratively verified,
/// and the project has the basics an administrator needs in order to review it.</summary>
public sealed record AgencyInvestmentReadinessDto(
    bool HasTitleAndDescription,
    bool HasFinancials,
    bool HasOwnershipDocument,
    bool OfficeIsVerified,
    bool IsOwner,
    bool CanSubmit);

/// <summary>The office's view of one of its projects. Deliberately has no risk assessment and no interested
/// investors: the first is the administrator's judgement, the second is personal data the office does not get.</summary>
public sealed record AgencyInvestmentDetailsDto(
    InvestmentProjectDetailsDto Project,
    string? RejectionReason,
    bool IsOwnershipVerified,
    bool CanEdit,
    InvestmentFinancialSummaryDto? Financials,
    IReadOnlyList<InvestmentDocumentDto> Documents,
    AgencyInvestmentReadinessDto Readiness);
