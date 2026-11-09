using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Domain.Investments.Entities;

namespace HudhudNestApi.Application.Investments.Interfaces;

public interface IInvestmentWatchlistRepository
{
    Task<bool> ExistsAsync(Guid userId, Guid investmentProjectId, CancellationToken ct = default);
    Task<InvestmentWatchlistItem?> GetAsync(Guid userId, Guid investmentProjectId, CancellationToken ct = default);
    Task<bool> ProjectExistsAndPublishedAsync(Guid investmentProjectId, CancellationToken ct = default);
    /// <summary>Ids of the people following the project, capped, for update notices (QA Phase 25, P25-D07).</summary>
    Task<IReadOnlyList<Guid>> ListWatcherIdsAsync(Guid investmentProjectId, int max, CancellationToken ct = default);
    void Add(InvestmentWatchlistItem item);
    void Remove(InvestmentWatchlistItem item);
    Task<IReadOnlyList<InvestmentWatchlistDto>> GetByUserIdAsync(Guid userId, CancellationToken ct = default);
}
