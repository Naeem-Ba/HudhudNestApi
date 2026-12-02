using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Domain.Investments.Entities;

namespace HudhudNestApi.Application.Investments.Interfaces;

public interface IInvestmentProjectFinancialsRepository
{
    Task<InvestmentProjectFinancials?> GetByProjectIdAsync(Guid investmentProjectId, CancellationToken ct = default);
    void Add(InvestmentProjectFinancials financials);
    Task<InvestmentFinancialSummaryDto?> GetSummaryAsync(Guid investmentProjectId, CancellationToken ct = default);

    /// <summary>The same summary regardless of the project's status: for the administrator reviewing a project and for
    /// the office that owns it. <see cref="GetSummaryAsync"/> stays the public, Published-only one.</summary>
    Task<InvestmentFinancialSummaryDto?> GetSummaryForStaffAsync(Guid investmentProjectId, CancellationToken ct = default);
}
