using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Agencies.Commands.SetAgencyLogo;
using HudhudNestApi.Application.Agencies.DTOs;
using HudhudNestApi.Application.Common.Enums;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Application.Marketing.HomeCards;

internal static class HomeCardMapper
{
    /// <summary>
    /// A card that cannot be published becomes a 422 that carries EVERY problem as a code (ARABIC_REQUIRED,
    /// LANGUAGE_INCOMPLETE:en, CTA_REQUIRES_LINK, ...), so the dashboard can tell the editor exactly what to finish.
    /// </summary>
    public static Exception NotPublishable(HomeCardNotPublishableException ex)
        => new HudhudNestApi.Application.Common.Exceptions.ValidationException(
            ex.Problems.Select(code => new FluentValidation.Results.ValidationFailure("publish", code) { ErrorCode = code }));

    public static HomeCardAdminDto ToAdminDto(HomeCard card, HomeCardTotalsDto totals, DateTime now)
        => new(
            card.Id, card.Status.ToString(), card.EffectiveStatus(now).ToString(), card.Priority,
            card.StartsAtUtc, card.EndsAtUtc, card.TimeZoneId, card.AccountAudience.ToString(),
            IntentNames(card.Intents), card.TargetGovernorateIds.ToList(), card.Badge.ToString(),
            card.ImageUrl, card.LinkUrl, card.ShowCta,
            card.Translations.OrderBy(t => t.Language, StringComparer.Ordinal)
                .Select(t => new HomeCardTranslationDto(t.Language, t.Title, t.Description, t.CtaLabel, t.IsAutoTranslated)).ToList(),
            card.PublishedAt, card.CreatedAt, card.UpdatedAt,
            card.PublishProblems(now), totals);

    public static IReadOnlyList<string> IntentNames(HomeCardIntents intents)
        => Enum.GetValues<HomeCardIntents>().Where(i => i != HomeCardIntents.None && intents.HasFlag(i)).Select(i => i.ToString()).ToList();

    public static HomeCardTotalsDto NoTotals => new(0, 0, 0);

    public static double Ctr(long impressions, long clicks) => impressions <= 0 ? 0d : Math.Round((double)clicks / impressions, 4);
}

// ── Reading ───────────────────────────────────────────────────────────────────────────────────

public sealed record GetAdminHomeCardsQuery(bool IncludeArchived) : IRequest<IReadOnlyList<HomeCardAdminDto>>;

public sealed class GetAdminHomeCardsQueryHandler : IRequestHandler<GetAdminHomeCardsQuery, IReadOnlyList<HomeCardAdminDto>>
{
    private readonly IHomeCardRepository _cards;
    public GetAdminHomeCardsQueryHandler(IHomeCardRepository cards) => _cards = cards;

    public async Task<IReadOnlyList<HomeCardAdminDto>> Handle(GetAdminHomeCardsQuery request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var cards = await _cards.ListAsync(request.IncludeArchived, ct);
        var totals = await _cards.GetTotalsAsync(cards.Select(c => c.Id).ToList(), ct);
        return cards.Select(c => HomeCardMapper.ToAdminDto(c, totals.GetValueOrDefault(c.Id, HomeCardMapper.NoTotals), now)).ToList();
    }
}

public sealed record GetAdminHomeCardQuery(Guid Id) : IRequest<HomeCardAdminDto>;

public sealed class GetAdminHomeCardQueryHandler : IRequestHandler<GetAdminHomeCardQuery, HomeCardAdminDto>
{
    private readonly IHomeCardRepository _cards;
    public GetAdminHomeCardQueryHandler(IHomeCardRepository cards) => _cards = cards;

    public async Task<HomeCardAdminDto> Handle(GetAdminHomeCardQuery request, CancellationToken ct)
    {
        var card = await _cards.GetAsync(request.Id, ct) ?? throw new NotFoundException("Card was not found.");
        var totals = await _cards.GetTotalsAsync([card.Id], ct);
        return HomeCardMapper.ToAdminDto(card, totals.GetValueOrDefault(card.Id, HomeCardMapper.NoTotals), DateTime.UtcNow);
    }
}

/// <summary>
/// The card exactly as a visitor of that language would receive it, drafts included. Admin-only; it counts nothing and
/// is never part of the public list. The page renders it with the real carousel card, not a look-alike.
/// </summary>
public sealed record PreviewHomeCardQuery(Guid Id, string Language) : IRequest<HomeSlideDto>;

public sealed class PreviewHomeCardQueryHandler : IRequestHandler<PreviewHomeCardQuery, HomeSlideDto>
{
    private readonly IHomeCardRepository _cards;
    public PreviewHomeCardQueryHandler(IHomeCardRepository cards) => _cards = cards;

    public async Task<HomeSlideDto> Handle(PreviewHomeCardQuery request, CancellationToken ct)
    {
        var card = await _cards.GetAsync(request.Id, ct) ?? throw new NotFoundException("Card was not found.");
        var language = GetHomeCardsQueryHandler.NormalizeLanguage(request.Language);
        if (card.Translations.All(t => t.Language != language))
            throw new HudhudNestApi.Application.Common.Exceptions.ValidationException("language", "هذه اللغة غير مفعّلة في البطاقة.", "LANGUAGE_NOT_ENABLED");

        return PromoRules.ToSlide(card, language);
    }
}

public sealed record GetHomeCardStatsQuery(Guid Id, int Days) : IRequest<HomeCardStatsDto>;

public sealed class GetHomeCardStatsQueryHandler : IRequestHandler<GetHomeCardStatsQuery, HomeCardStatsDto>
{
    private readonly IHomeCardRepository _cards;
    public GetHomeCardStatsQueryHandler(IHomeCardRepository cards) => _cards = cards;

    public async Task<HomeCardStatsDto> Handle(GetHomeCardStatsQuery request, CancellationToken ct)
    {
        _ = await _cards.GetAsync(request.Id, ct) ?? throw new NotFoundException("Card was not found.");
        var days = Math.Clamp(request.Days, 1, 365);
        return await _cards.GetStatsAsync(request.Id, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-(days - 1)), ct);
    }
}

// ── Writing ───────────────────────────────────────────────────────────────────────────────────

public sealed record SaveHomeCardCommand(Guid? Id, HomeCardUpsertRequest Body, Guid AdminUserId, string? IpAddress) : IRequest<HomeCardAdminDto>;

public sealed class SaveHomeCardCommandValidator : AbstractValidator<SaveHomeCardCommand>
{
    private static readonly System.Text.RegularExpressions.Regex ZoneId = new(@"^[A-Za-z_]+(/[A-Za-z0-9_+\-]+){0,2}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public SaveHomeCardCommandValidator(IOptions<HomeCardsOptions> options)
    {
        var hosts = options.Value.AllowedExternalHosts;

        RuleFor(x => x.Body).NotNull();
        When(x => x.Body is not null, () =>
        {
            RuleFor(x => x.Body.Priority).InclusiveBetween(0, HomeCard.MaxPriority).WithErrorCode("PRIORITY_INVALID").WithName("priority");

            RuleFor(x => x.Body).Must(b => b.StartsAtUtc is null || b.EndsAtUtc is null || b.EndsAtUtc > b.StartsAtUtc)
                .WithName("endsAtUtc").WithMessage("نهاية العرض يجب أن تكون بعد بدايته.").WithErrorCode("SCHEDULE_END_BEFORE_START");

            RuleFor(x => x.Body.TimeZoneId).Must(z => string.IsNullOrWhiteSpace(z) || (z.Length <= 64 && ZoneId.IsMatch(z.Trim())))
                .WithName("timeZoneId").WithMessage("المنطقة الزمنية غير صالحة.").WithErrorCode("TIMEZONE_INVALID");

            RuleFor(x => x.Body.AccountAudience).Must(a => Enum.TryParse<HomeCardAccountAudience>(a, true, out var v) && Enum.IsDefined(v))
                .WithName("accountAudience").WithMessage("الجمهور غير صالح.").WithErrorCode("AUDIENCE_INVALID");

            RuleFor(x => x.Body.Badge).Must(b => Enum.TryParse<HomeCardBadge>(b, true, out var v) && Enum.IsDefined(v))
                .WithName("badge").WithMessage("الشارة غير صالحة.").WithErrorCode("BADGE_INVALID");

            RuleFor(x => x.Body.Intents).Must(list => (list ?? []).All(i => Enum.TryParse<HomeCardIntents>(i, true, out var v) && v != HomeCardIntents.None && Enum.IsDefined(v)))
                .WithName("intents").WithMessage("نوع الباحث غير صالح.").WithErrorCode("INTENT_INVALID");

            RuleFor(x => x.Body.TargetGovernorateIds).Must(ids => (ids ?? []).Count <= HomeCard.MaxTargetGovernorates && (ids ?? []).All(i => i > 0))
                .WithName("targetGovernorateIds").WithMessage("المحافظات المستهدفة غير صالحة.").WithErrorCode("GOVERNORATES_INVALID");

            RuleFor(x => x.Body.LinkUrl).Must(url => string.IsNullOrWhiteSpace(url) || HomeCardLink.TryNormalize(url, hosts, out _, out _))
                .WithName("linkUrl").WithMessage("الرابط غير مسموح: مسار داخلي من الموقع أو https لموقع مسموح فقط.").WithErrorCode("LINK_NOT_ALLOWED");

            RuleFor(x => x.Body.Translations).NotNull().Must(t => t is { Count: <= 4 })
                .WithName("translations").WithMessage("أربع لغات كحد أقصى.").WithErrorCode("TRANSLATIONS_INVALID");
            RuleFor(x => x.Body.Translations).Must(t => (t ?? []).Select(x => x.Language).Distinct().Count() == (t ?? []).Count
                    && (t ?? []).All(x => HomeCard.Languages.Contains(x.Language)))
                .WithName("translations").WithMessage("لغة غير معروفة أو مكررة.").WithErrorCode("LANGUAGE_INVALID");
            RuleFor(x => x.Body.Translations).Must(t => (t ?? []).All(x =>
                    (x.Title ?? string.Empty).Trim().Length <= HomeCard.TitleMaxLength &&
                    (x.Description ?? string.Empty).Trim().Length <= HomeCard.DescriptionMaxLength &&
                    (x.CtaLabel ?? string.Empty).Trim().Length <= HomeCard.CtaMaxLength))
                .WithName("translations").WithMessage("نص أطول من الحد المسموح.").WithErrorCode("TEXT_TOO_LONG");
        });
    }
}

public sealed class SaveHomeCardCommandHandler : IRequestHandler<SaveHomeCardCommand, HomeCardAdminDto>
{
    private readonly IHomeCardRepository _cards;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;
    private readonly HomeCardsOptions _options;
    private readonly IHomeCardAutoTranslator _translator;

    public SaveHomeCardCommandHandler(
        IHomeCardRepository cards, IUnitOfWork uow, IAuditLogService audit, IOptions<HomeCardsOptions> options, IHomeCardAutoTranslator translator)
    { _cards = cards; _uow = uow; _audit = audit; _options = options.Value; _translator = translator; }

    public async Task<HomeCardAdminDto> Handle(SaveHomeCardCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var body = request.Body;
        var card = request.Id is { } id
            ? await _cards.GetAsync(id, ct) ?? throw new NotFoundException("Card was not found.")
            : null;

        string? link = null;
        if (!string.IsNullOrWhiteSpace(body.LinkUrl))
            HomeCardLink.TryNormalize(body.LinkUrl, _options.AllowedExternalHosts, out link, out _);

        // Languages marked "automatic" are translated from the Arabic text now (nothing is saved if that fails).
        var translations = await _translator.BuildAsync(body.Translations, card?.Translations ?? [], ct);

        var isNew = card is null;
        card ??= HomeCard.Create(request.AdminUserId, now);

        card.UpdateContent(
            body.Priority, ToUtc(body.StartsAtUtc), ToUtc(body.EndsAtUtc), body.TimeZoneId,
            Enum.Parse<HomeCardAccountAudience>(body.AccountAudience, true),
            (body.Intents ?? []).Aggregate(HomeCardIntents.None, (acc, i) => acc | Enum.Parse<HomeCardIntents>(i, true)),
            body.TargetGovernorateIds, Enum.Parse<HomeCardBadge>(body.Badge, true), link, body.ShowCta,
            translations, request.AdminUserId, now);

        // A card visitors can see must stay publishable after an edit: an edit never leaves a live card half-written.
        if (card.Status == HomeCardStatus.Published)
        {
            var problems = card.PublishProblems(now);
            if (problems.Count > 0)
                throw HomeCardMapper.NotPublishable(new HomeCardNotPublishableException(problems));
        }

        if (isNew)
            await _cards.AddAsync(card, ct);

        await _uow.SaveChangesAsync(ct);
        await _audit.LogAsync(request.AdminUserId, AuditActions.HomeCardSavedByAdmin, request.IpAddress, null,
            JsonSerializer.Serialize(new { cardId = card.Id, created = isNew }), ct);

        var totals = await _cards.GetTotalsAsync([card.Id], ct);
        return HomeCardMapper.ToAdminDto(card, totals.GetValueOrDefault(card.Id, HomeCardMapper.NoTotals), now);
    }

    /// <summary>The administrator sends instants; an unspecified kind is read as UTC so the stored schedule is never shifted by the server's zone.</summary>
    private static DateTime? ToUtc(DateTime? value)
        => value is { } v ? (v.Kind == DateTimeKind.Utc ? v : v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc)) : null;
}

public enum HomeCardTransition { Publish, Pause, Archive, Unarchive }

public sealed record ChangeHomeCardStatusCommand(Guid Id, HomeCardTransition Transition, Guid AdminUserId, string? IpAddress) : IRequest<HomeCardAdminDto>;

public sealed class ChangeHomeCardStatusCommandHandler : IRequestHandler<ChangeHomeCardStatusCommand, HomeCardAdminDto>
{
    private readonly IHomeCardRepository _cards;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public ChangeHomeCardStatusCommandHandler(IHomeCardRepository cards, IUnitOfWork uow, IAuditLogService audit)
    { _cards = cards; _uow = uow; _audit = audit; }

    public async Task<HomeCardAdminDto> Handle(ChangeHomeCardStatusCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var card = await _cards.GetAsync(request.Id, ct) ?? throw new NotFoundException("Card was not found.");

        string action;
        switch (request.Transition)
        {
            case HomeCardTransition.Publish:
                try { card.Publish(request.AdminUserId, now); }
                catch (HomeCardNotPublishableException ex) { throw HomeCardMapper.NotPublishable(ex); }
                action = AuditActions.HomeCardPublishedByAdmin;
                break;
            case HomeCardTransition.Pause: card.Pause(request.AdminUserId, now); action = AuditActions.HomeCardPausedByAdmin; break;
            case HomeCardTransition.Archive: card.Archive(request.AdminUserId, now); action = AuditActions.HomeCardArchivedByAdmin; break;
            default: card.Unarchive(request.AdminUserId, now); action = AuditActions.HomeCardSavedByAdmin; break;
        }

        await _uow.SaveChangesAsync(ct);
        await _audit.LogAsync(request.AdminUserId, action, request.IpAddress, null,
            JsonSerializer.Serialize(new { cardId = card.Id, status = card.Status.ToString() }), ct);

        var totals = await _cards.GetTotalsAsync([card.Id], ct);
        return HomeCardMapper.ToAdminDto(card, totals.GetValueOrDefault(card.Id, HomeCardMapper.NoTotals), now);
    }
}

public sealed record DeleteHomeCardCommand(Guid Id, Guid AdminUserId, string? IpAddress) : IRequest;

public sealed class DeleteHomeCardCommandHandler : IRequestHandler<DeleteHomeCardCommand>
{
    private readonly IHomeCardRepository _cards;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public DeleteHomeCardCommandHandler(IHomeCardRepository cards, IUnitOfWork uow, IAuditLogService audit)
    { _cards = cards; _uow = uow; _audit = audit; }

    public async Task Handle(DeleteHomeCardCommand request, CancellationToken ct)
    {
        var card = await _cards.GetAsync(request.Id, ct) ?? throw new NotFoundException("Card was not found.");
        try
        {
            card.SoftDelete(request.AdminUserId, DateTime.UtcNow);
        }
        catch (HomeCardDeleteBlockedException ex)
        {
            throw new ConflictException(ex.Message, "CARD_MUST_BE_ARCHIVED");
        }

        await _uow.SaveChangesAsync(ct);
        await _audit.LogAsync(request.AdminUserId, AuditActions.HomeCardDeletedByAdmin, request.IpAddress, null,
            JsonSerializer.Serialize(new { cardId = card.Id }), ct);
    }
}

/// <summary>Upload or remove the card's picture. Same type/size/signature rules and "old file removed only after the new one is saved" order as an office logo.</summary>
public sealed record SetHomeCardImageCommand(Guid Id, SetAgencyLogoFileDto? File, Guid AdminUserId, string? IpAddress) : IRequest<HomeCardImageResult>;

public sealed class SetHomeCardImageCommandHandler : IRequestHandler<SetHomeCardImageCommand, HomeCardImageResult>
{
    public const long MaxImageSize = 3_000_000;

    private readonly IHomeCardRepository _cards;
    private readonly IMediaStorageService _storage;
    private readonly IMediaFolderBuilder _folders;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public SetHomeCardImageCommandHandler(
        IHomeCardRepository cards, IMediaStorageService storage, IMediaFolderBuilder folders, IUnitOfWork uow, IAuditLogService audit)
    { _cards = cards; _storage = storage; _folders = folders; _uow = uow; _audit = audit; }

    public async Task<HomeCardImageResult> Handle(SetHomeCardImageCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var card = await _cards.GetAsync(request.Id, ct) ?? throw new NotFoundException("Card was not found.");
        var previous = card.ImagePublicId;

        if (request.File is null)
        {
            card.ClearImage(request.AdminUserId, now);
        }
        else
        {
            var error = await SetAgencyLogoCommandHandler.ValidateLogoFileAsync(request.File, MaxImageSize, ct);
            if (error is not null)
                return new HomeCardImageResult(false, error, null);

            if (request.File.Content.CanSeek)
                request.File.Content.Position = 0;
            await using var content = request.File.Content;

            var folder = _folders.BuildFolder(MediaEntityType.HomeCard, card.Id, MediaCategories.Cover);
            var upload = await _storage.UploadImageAsync(content, request.File.FileName, request.File.ContentType, folder, ct);
            if (!upload.Succeeded)
                return new HomeCardImageResult(false, upload.ErrorMessage, null);

            card.SetImage(upload.Url, upload.PublicId, request.AdminUserId, now);
        }

        await _uow.SaveChangesAsync(ct);

        if (!string.IsNullOrWhiteSpace(previous) && previous != card.ImagePublicId)
        {
            try { await _storage.DeleteImageAsync(previous, ct); }
            catch { /* the new picture is already saved; a leftover file in storage is harmless */ }
        }

        await _audit.LogAsync(request.AdminUserId, AuditActions.HomeCardSavedByAdmin, request.IpAddress, null,
            JsonSerializer.Serialize(new { cardId = card.Id, image = request.File is not null }), ct);

        var totals = await _cards.GetTotalsAsync([card.Id], ct);
        return new HomeCardImageResult(true, null, HomeCardMapper.ToAdminDto(card, totals.GetValueOrDefault(card.Id, HomeCardMapper.NoTotals), now));
    }
}
