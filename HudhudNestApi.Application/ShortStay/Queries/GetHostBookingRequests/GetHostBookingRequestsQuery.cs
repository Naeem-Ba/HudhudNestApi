using MediatR;
using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Application.ShortStay.Interfaces;
using HudhudNestApi.Application.ShortStay.Mapping;
using HudhudNestApi.Application.Users.Interfaces;

namespace HudhudNestApi.Application.ShortStay.Queries.GetHostBookingRequests;

/// <summary>Bookings made AGAINST every listing owned by this host, across all their units.</summary>
public sealed record GetHostBookingRequestsQuery(Guid HostId) : IRequest<IReadOnlyList<BookingDto>>;

public sealed class GetHostBookingRequestsQueryHandler
    : IRequestHandler<GetHostBookingRequestsQuery, IReadOnlyList<BookingDto>>
{
    private readonly IBookingRepository _bookings;
    private readonly IBookingMessageRepository _messages;
    private readonly IUserDirectoryReadService _users;

    public GetHostBookingRequestsQueryHandler(
        IBookingRepository bookings, IBookingMessageRepository messages, IUserDirectoryReadService users)
    {
        _bookings = bookings;
        _messages = messages;
        _users = users;
    }

    public async Task<IReadOnlyList<BookingDto>> Handle(GetHostBookingRequestsQuery request, CancellationToken ct)
    {
        var bookings = await _bookings.GetByHostIdAsync(request.HostId, ct);
        if (bookings.Count == 0) return Array.Empty<BookingDto>();

        var unread = await _messages.CountUnreadAsync(request.HostId, bookings.Select(b => b.Id).ToList(), ct);

        // One lookup per distinct guest; only the display name leaves the directory.
        var names = new Dictionary<Guid, string>();
        foreach (var guestId in bookings.Select(b => b.GuestId).Distinct())
        {
            var entry = await _users.GetActiveByIdAsync(guestId, ct);
            if (entry is not null) names[guestId] = entry.DisplayName;
        }

        return bookings
            .Select(b => b.ToDto(b.Unit!.RoomType.ShortStayListing, request.HostId) with
            {
                GuestName = names.GetValueOrDefault(b.GuestId),
                UnreadMessageCount = unread.GetValueOrDefault(b.Id),
            })
            .ToList();
    }
}
