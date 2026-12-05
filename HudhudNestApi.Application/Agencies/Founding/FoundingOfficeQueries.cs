using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Enums;

namespace HudhudNestApi.Application.Agencies.Founding;

public sealed record GetFoundingOfficeStatisticsQuery : IRequest<FoundingOfficeStatisticsDto>;

public sealed class GetFoundingOfficeStatisticsQueryHandler : IRequestHandler<GetFoundingOfficeStatisticsQuery, FoundingOfficeStatisticsDto>
{
    private readonly IFoundingOfficeReader _reader;
    public GetFoundingOfficeStatisticsQueryHandler(IFoundingOfficeReader reader) => _reader = reader;

    public Task<FoundingOfficeStatisticsDto> Handle(GetFoundingOfficeStatisticsQuery request, CancellationToken ct)
        => _reader.GetStatisticsAsync(DateTime.UtcNow, ct);
}

public static class FoundingOfficeProvinceSorts
{
    public static readonly IReadOnlyList<string> All = ["count", "name", "granted", "revoked", "remaining"];
}

/// <summary>Every governorate with its counts (zeros included), searchable and sortable.</summary>
public sealed record GetFoundingOfficesByProvinceQuery(
    string? Search = null, string SortBy = "count", bool Descending = true)
    : IRequest<IReadOnlyList<FoundingOfficeProvinceDto>>;

public sealed class GetFoundingOfficesByProvinceQueryValidator : AbstractValidator<GetFoundingOfficesByProvinceQuery>
{
    public GetFoundingOfficesByProvinceQueryValidator()
    {
        RuleFor(x => x.Search).MaximumLength(100).OverridePropertyName("search");
        RuleFor(x => x.SortBy).Must(s => FoundingOfficeProvinceSorts.All.Contains(s)).OverridePropertyName("sortBy");
    }
}

public sealed class GetFoundingOfficesByProvinceQueryHandler
    : IRequestHandler<GetFoundingOfficesByProvinceQuery, IReadOnlyList<FoundingOfficeProvinceDto>>
{
    private readonly IFoundingOfficeReader _reader;
    public GetFoundingOfficesByProvinceQueryHandler(IFoundingOfficeReader reader) => _reader = reader;

    public Task<IReadOnlyList<FoundingOfficeProvinceDto>> Handle(GetFoundingOfficesByProvinceQuery request, CancellationToken ct)
        => _reader.GetProvincesAsync(
            string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim(),
            request.SortBy, request.Descending, false, ct);
}

/// <summary>Targets for every governorate (null count = no target); <c>OnlyWithTarget</c> hides the others.</summary>
public sealed record GetFoundingOfficeRegionalTargetsQuery(bool OnlyWithTarget = false)
    : IRequest<IReadOnlyList<FoundingOfficeProvinceDto>>;

public sealed class GetFoundingOfficeRegionalTargetsQueryHandler
    : IRequestHandler<GetFoundingOfficeRegionalTargetsQuery, IReadOnlyList<FoundingOfficeProvinceDto>>
{
    private readonly IFoundingOfficeReader _reader;
    public GetFoundingOfficeRegionalTargetsQueryHandler(IFoundingOfficeReader reader) => _reader = reader;

    public Task<IReadOnlyList<FoundingOfficeProvinceDto>> Handle(GetFoundingOfficeRegionalTargetsQuery request, CancellationToken ct)
        => _reader.GetProvincesAsync(null, "remaining", true, request.OnlyWithTarget, ct);
}

public sealed record GetFoundingOfficeProvinceDetailQuery(int GovernorateId) : IRequest<FoundingOfficeProvinceDetailDto>;

public sealed class GetFoundingOfficeProvinceDetailQueryHandler
    : IRequestHandler<GetFoundingOfficeProvinceDetailQuery, FoundingOfficeProvinceDetailDto>
{
    private readonly IFoundingOfficeReader _reader;
    public GetFoundingOfficeProvinceDetailQueryHandler(IFoundingOfficeReader reader) => _reader = reader;

    public async Task<FoundingOfficeProvinceDetailDto> Handle(GetFoundingOfficeProvinceDetailQuery request, CancellationToken ct)
        => await _reader.GetProvinceDetailAsync(request.GovernorateId, ct)
           ?? throw new NotFoundException("Governorate was not found.");
}

public sealed record GetFoundingOfficesQuery(FoundingOfficeFilter Filter) : IRequest<PagedResult<FoundingOfficeListItemDto>>;

public sealed class GetFoundingOfficesQueryValidator : AbstractValidator<GetFoundingOfficesQuery>
{
    public GetFoundingOfficesQueryValidator()
    {
        RuleFor(x => x.Filter.Page).GreaterThanOrEqualTo(1).OverridePropertyName("page");
        RuleFor(x => x.Filter.PageSize).InclusiveBetween(1, 100).OverridePropertyName("pageSize");
        RuleFor(x => x.Filter.Search).MaximumLength(100).OverridePropertyName("search");
        RuleFor(x => x.Filter.Status).IsInEnum().When(x => x.Filter.Status.HasValue).OverridePropertyName("status");
        RuleFor(x => x.Filter.Sort).IsInEnum().OverridePropertyName("sort");
    }
}

public sealed class GetFoundingOfficesQueryHandler : IRequestHandler<GetFoundingOfficesQuery, PagedResult<FoundingOfficeListItemDto>>
{
    private readonly IFoundingOfficeReader _reader;
    public GetFoundingOfficesQueryHandler(IFoundingOfficeReader reader) => _reader = reader;

    public Task<PagedResult<FoundingOfficeListItemDto>> Handle(GetFoundingOfficesQuery request, CancellationToken ct)
        => _reader.SearchAsync(request.Filter with
        {
            Search = string.IsNullOrWhiteSpace(request.Filter.Search) ? null : request.Filter.Search.Trim(),
        }, ct);
}

/// <summary>The history, newest first, for all offices or one (AgencyId).</summary>
public sealed record GetFoundingOfficeHistoryQuery(FoundingOfficeHistoryFilter Filter)
    : IRequest<PagedResult<FoundingOfficeHistoryItemDto>>;

public sealed class GetFoundingOfficeHistoryQueryValidator : AbstractValidator<GetFoundingOfficeHistoryQuery>
{
    public GetFoundingOfficeHistoryQueryValidator()
    {
        RuleFor(x => x.Filter.Page).GreaterThanOrEqualTo(1).OverridePropertyName("page");
        RuleFor(x => x.Filter.PageSize).InclusiveBetween(1, 100).OverridePropertyName("pageSize");
        RuleFor(x => x.Filter.Type).IsInEnum().When(x => x.Filter.Type.HasValue).OverridePropertyName("type");
    }
}

public sealed class GetFoundingOfficeHistoryQueryHandler
    : IRequestHandler<GetFoundingOfficeHistoryQuery, PagedResult<FoundingOfficeHistoryItemDto>>
{
    private readonly IFoundingOfficeReader _reader;
    public GetFoundingOfficeHistoryQueryHandler(IFoundingOfficeReader reader) => _reader = reader;

    public Task<PagedResult<FoundingOfficeHistoryItemDto>> Handle(GetFoundingOfficeHistoryQuery request, CancellationToken ct)
        => _reader.GetHistoryAsync(request.Filter, ct);
}

/// <summary>The facts the grant dialog shows before the administrator confirms.</summary>
public sealed record GetFoundingOfficeEligibilityQuery(Guid AgencyId) : IRequest<FoundingOfficeEligibilityDto>;

public sealed class GetFoundingOfficeEligibilityQueryHandler
    : IRequestHandler<GetFoundingOfficeEligibilityQuery, FoundingOfficeEligibilityDto>
{
    private readonly IFoundingOfficeReader _reader;
    public GetFoundingOfficeEligibilityQueryHandler(IFoundingOfficeReader reader) => _reader = reader;

    public async Task<FoundingOfficeEligibilityDto> Handle(GetFoundingOfficeEligibilityQuery request, CancellationToken ct)
        => await _reader.GetEligibilityAsync(request.AgencyId, ct)
           ?? throw new NotFoundException("Agency was not found.");
}
