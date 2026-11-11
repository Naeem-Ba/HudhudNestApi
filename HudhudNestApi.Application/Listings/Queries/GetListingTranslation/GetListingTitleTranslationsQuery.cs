using MediatR;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Domain.Listings.Translations;

namespace HudhudNestApi.Application.Listings.Queries.GetListingTranslation;

/// <summary>
/// Ensures (reads, or creates and stores) the titles of the listings a visitor is looking at in a list, in
/// <paramref name="Language"/>. Unlike <see cref="GetListingTranslationQuery"/> it never answers "not found": a listing
/// that does not exist or is not public is reported per item, so one stale card cannot fail the whole page.
/// </summary>
public sealed record GetListingTitleTranslationsQuery(IReadOnlyList<ListingRef> Listings, string Language)
    : IRequest<ListingTitleTranslationsDto>;

public sealed class GetListingTitleTranslationsQueryHandler
    : IRequestHandler<GetListingTitleTranslationsQuery, ListingTitleTranslationsDto>
{
    private readonly IListingTranslationService _translations;

    public GetListingTitleTranslationsQueryHandler(IListingTranslationService translations) => _translations = translations;

    public Task<ListingTitleTranslationsDto> Handle(GetListingTitleTranslationsQuery request, CancellationToken cancellationToken)
        => _translations.EnsureTitlesAsync(request.Listings, request.Language, cancellationToken);
}
