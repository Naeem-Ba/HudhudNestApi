using System.Text.Json;
using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Site;

namespace HudhudNestApi.Application.Site;

/// <summary>What the footer needs for one account: platform, address, order. Inactive links are never public.</summary>
public sealed record PublicSocialLinkDto(SiteSocialPlatform Platform, string Url);

public sealed record AdminSocialLinkDto(SiteSocialPlatform Platform, string? Url, bool IsActive, int SortOrder, bool IsConfigured);

public sealed record SaveSocialLinkRequest(string? Url, bool IsActive, int SortOrder);

public interface ISocialLinkRepository
{
    Task<IReadOnlyList<SiteSocialLink>> ListAsync(CancellationToken ct = default);
    Task<SiteSocialLink?> GetAsync(SiteSocialPlatform platform, CancellationToken ct = default);
    Task AddAsync(SiteSocialLink link, CancellationToken ct = default);
}

/// <summary>Public, anonymous: only active links, in the administrator's order.</summary>
public sealed record GetPublicSocialLinksQuery : IRequest<IReadOnlyList<PublicSocialLinkDto>>;

public sealed class GetPublicSocialLinksQueryHandler : IRequestHandler<GetPublicSocialLinksQuery, IReadOnlyList<PublicSocialLinkDto>>
{
    private readonly ISocialLinkRepository _links;
    public GetPublicSocialLinksQueryHandler(ISocialLinkRepository links) => _links = links;

    public async Task<IReadOnlyList<PublicSocialLinkDto>> Handle(GetPublicSocialLinksQuery request, CancellationToken ct)
        => (await _links.ListAsync(ct))
            .Where(l => l.IsActive)
            .OrderBy(l => l.SortOrder).ThenBy(l => l.Platform)
            .Select(l => new PublicSocialLinkDto(l.Platform, l.Url))
            .ToList();
}

/// <summary>Admin: every supported platform, configured or not, so the screen can offer "add" for an empty one.</summary>
public sealed record GetAdminSocialLinksQuery : IRequest<IReadOnlyList<AdminSocialLinkDto>>;

public sealed class GetAdminSocialLinksQueryHandler : IRequestHandler<GetAdminSocialLinksQuery, IReadOnlyList<AdminSocialLinkDto>>
{
    private readonly ISocialLinkRepository _links;
    public GetAdminSocialLinksQueryHandler(ISocialLinkRepository links) => _links = links;

    public async Task<IReadOnlyList<AdminSocialLinkDto>> Handle(GetAdminSocialLinksQuery request, CancellationToken ct)
    {
        var saved = (await _links.ListAsync(ct)).ToDictionary(l => l.Platform);
        return Enum.GetValues<SiteSocialPlatform>()
            .Select(p => saved.TryGetValue(p, out var l)
                ? new AdminSocialLinkDto(p, l.Url, l.IsActive, l.SortOrder, true)
                : new AdminSocialLinkDto(p, null, false, 100 + (int)p, false))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Platform)
            .ToList();
    }
}

/// <summary>Adds or edits one platform's link. The address must be https on that platform's own domain.</summary>
public sealed record SaveSocialLinkCommand(SiteSocialPlatform Platform, string? Url, bool IsActive, int SortOrder, Guid AdminUserId, string? IpAddress)
    : IRequest<AdminSocialLinkDto>;

public sealed class SaveSocialLinkCommandValidator : AbstractValidator<SaveSocialLinkCommand>
{
    public SaveSocialLinkCommandValidator()
    {
        RuleFor(x => x.Platform).IsInEnum();
        RuleFor(x => x.SortOrder).InclusiveBetween(0, 1000).WithMessage("ترتيب الظهور بين 0 و1000.").WithErrorCode("SORT_INVALID");
        RuleFor(x => x).Must(c => SiteSocialLink.TryNormalize(c.Platform, c.Url, out _))
            .WithName("url").WithMessage("رابط الحساب غير صالح لهذه المنصة: يجب أن يبدأ بـ https وأن يكون على موقع المنصة نفسه.")
            .WithErrorCode("SOCIAL_URL_INVALID");
    }
}

public sealed class SaveSocialLinkCommandHandler : IRequestHandler<SaveSocialLinkCommand, AdminSocialLinkDto>
{
    private readonly ISocialLinkRepository _links;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public SaveSocialLinkCommandHandler(ISocialLinkRepository links, IUnitOfWork uow, IAuditLogService audit)
    { _links = links; _uow = uow; _audit = audit; }

    public async Task<AdminSocialLinkDto> Handle(SaveSocialLinkCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var link = await _links.GetAsync(request.Platform, ct);
        if (link is null)
        {
            link = SiteSocialLink.Create(request.Platform, request.Url!, request.IsActive, request.SortOrder, request.AdminUserId, now);
            await _links.AddAsync(link, ct);
        }
        else
        {
            link.Update(request.Url!, request.IsActive, request.SortOrder, request.AdminUserId, now);
        }

        await _uow.SaveChangesAsync(ct);
        await _audit.LogAsync(request.AdminUserId, AuditActions.SocialLinkChangedByAdmin, request.IpAddress, null,
            JsonSerializer.Serialize(new { platform = request.Platform.ToString(), active = link.IsActive }), ct);
        return new AdminSocialLinkDto(link.Platform, link.Url, link.IsActive, link.SortOrder, true);
    }
}
