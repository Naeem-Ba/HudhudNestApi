using MediatR;
using HudhudNestApi.Application.Growth;
using HudhudNestApi.Domain.Growth.Entities;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Search.Interfaces;
using HudhudNestApi.Domain.Search.Entities;

namespace HudhudNestApi.Application.Search.Commands.CreateSavedSearch;

public sealed class CreateSavedSearchCommandHandler
    : IRequestHandler<CreateSavedSearchCommand, Guid>
{
    /// <summary>
    /// Every saved search is scanned by the background matcher on each run and can raise notifications,
    /// so one user must not hold an unbounded number (QA Phase 12, P12-D02).
    /// </summary>
    public const int MaxSavedSearchesPerUser = 20;

    private readonly ISavedSearchRepository _repo;
    private readonly IUnitOfWork _uow;
    private readonly IGrowthEventRecorder _growth;

    public CreateSavedSearchCommandHandler(ISavedSearchRepository repo, IUnitOfWork uow, IGrowthEventRecorder? growth = null)
    {
        _repo = repo;
        _uow = uow;
        _growth = growth ?? NullGrowthEventRecorder.Instance;
    }

    public async Task<Guid> Handle(CreateSavedSearchCommand request, CancellationToken cancellationToken)
    {
        var existing = await _repo.GetByUserIdAsync(request.UserId, cancellationToken);
        if (existing.Count >= MaxSavedSearchesPerUser)
            throw new ConflictException($"وصلتَ إلى الحد الأقصى للبحوث المحفوظة ({MaxSavedSearchesPerUser}). احذف بحثًا قديمًا لإضافة بحث جديد.");

        var savedSearch = SavedSearch.Create(
            userId: request.UserId,
            name: request.Name,
            countryCode: request.CountryCode,
            city: request.City,
            region: request.Region,
            governorateId: request.GovernorateId,
            districtId: request.DistrictId,
            neighborhoodId: request.NeighborhoodId,
            propertyTypeId: request.PropertyTypeId,
            listingType: request.ListingType,
            minPrice: request.MinPrice,
            maxPrice: request.MaxPrice,
            currencyCode: request.CurrencyCode,
            minRooms: request.MinRooms,
            maxRooms: request.MaxRooms,
            minArea: request.MinArea,
            maxArea: request.MaxArea,
            hasBalcony: request.HasBalcony,
            hasElevator: request.HasElevator,
            hasParkingSpace: request.HasParkingSpace,
            frequency: request.Frequency ?? Domain.Search.Enums.SavedSearchFrequency.Instant,
            floorFrom: request.FloorFrom,
            floorTo: request.FloorTo);

        _repo.Add(savedSearch);
        await _uow.SaveChangesAsync(cancellationToken);
        await _growth.RecordAsync(GrowthEventNames.SavedSearchCreated, $"saved_search_created:{savedSearch.Id:N}",
            request.UserId, subjectId: savedSearch.Id, ct: cancellationToken);

        return savedSearch.Id;
    }
}
