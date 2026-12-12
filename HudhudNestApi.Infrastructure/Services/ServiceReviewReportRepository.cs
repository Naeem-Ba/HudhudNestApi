using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Common.Paging;
using HudhudNestApi.Application.Services.DTOs;
using HudhudNestApi.Application.Services.Interfaces;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Services;

public sealed class ServiceReviewReportRepository : IServiceReviewReportRepository
{
    private readonly AppDbContext _db;
    public ServiceReviewReportRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(ServiceReviewReport report, CancellationToken ct = default)
        => await _db.ServiceReviewReports.AddAsync(report, ct);

    public async Task<bool> ExistsAsync(Guid serviceReviewId, Guid reporterId, CancellationToken ct = default)
        => await _db.ServiceReviewReports.AnyAsync(r => r.ServiceReviewId == serviceReviewId && r.ReporterId == reporterId, ct);

    public async Task<ServiceReviewReport?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.ServiceReviewReports.FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<IReadOnlyList<AdminServiceReviewReportDto>> SearchAsync(
        ServiceReviewReportStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var query =
            from report in _db.ServiceReviewReports
            join review in _db.ServiceReviews on report.ServiceReviewId equals review.Id
            join reporter in _db.UserAccounts on report.ReporterId equals reporter.Id into reporters
            from reporter in reporters.DefaultIfEmpty()
            where status == null || report.Status == status
            orderby report.CreatedAt descending, report.Id
            select new
            {
                report.Id,
                report.ServiceReviewId,
                review.ServiceRequestId,
                review.ServiceProviderId,
                Name = reporter == null ? null : reporter.DisplayName,
                First = reporter == null ? null : reporter.FirstName,
                Last = reporter == null ? null : reporter.LastName,
                report.Reason,
                report.Note,
                report.Status,
                review.Rating,
                review.Comment,
                review.IsHidden,
                report.CreatedAt,
                report.ResolvedAt,
                report.ResolutionNote,
            };

        var rows = await query.SkipPage(page, pageSize).Take(pageSize).ToListAsync(ct);
        return rows.Select(x => new AdminServiceReviewReportDto(
            x.Id, x.ServiceReviewId, x.ServiceRequestId, x.ServiceProviderId,
            string.IsNullOrWhiteSpace(x.Name) ? $"{x.First} {x.Last}".Trim() : x.Name!,
            x.Reason.ToString(), x.Note, x.Status.ToString(), x.Rating, x.Comment, x.IsHidden, x.CreatedAt, x.ResolvedAt, x.ResolutionNote)).ToList();
    }
}
