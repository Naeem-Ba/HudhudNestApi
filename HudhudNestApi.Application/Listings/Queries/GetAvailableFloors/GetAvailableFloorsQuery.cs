using MediatR;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Properties.DTOs;

namespace HudhudNestApi.Application.Listings.Queries.GetAvailableFloors;

/// <summary>
/// The floors available among the listings matching every filter except the floor filter itself. Takes the list's own
/// filter object, so the floor choices always answer the same question the list does (no parallel filter logic).
/// </summary>
public sealed record GetAvailableFloorsQuery(PropertyFilterDto Filter) : IRequest<AvailableFloorsDto>;
