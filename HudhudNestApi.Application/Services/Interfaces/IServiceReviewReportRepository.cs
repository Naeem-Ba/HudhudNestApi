using HudhudNestApi.Application.Services.DTOs;
using HudhudNestApi.Domain.Services.Entities;

namespace HudhudNestApi.Application.Services.Interfaces;

public interface IServiceReviewReportRepository
{
    Task AddAsync(ServiceReviewReport report, CancellationToken ct = default);

    Task<bool> ExistsAsync(Guid serviceReviewId, Guid reporterId, CancellationToken ct = default);

    Task<ServiceReviewReport?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>Admin queue, newest first; status null = all.</summary>
    Task<IReadOnlyList<AdminServiceReviewReportDto>> SearchAsync(
        ServiceReviewReportStatus? status, int page, int pageSize, CancellationToken ct = default);
}
