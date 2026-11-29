using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Application.ShortStay.Interfaces;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Application.Users.Messaging;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Application.ShortStay.Messaging;

/// <summary>One message of a booking thread. <c>Mine</c> is relative to the caller.</summary>
public sealed record BookingMessageDto(Guid Id, Guid SenderUserId, bool Mine, string Body, DateTime CreatedAt, DateTime? ReadAt);

/// <summary>
/// The thread of one booking plus what the page needs to show around it. The other party is named, never given
/// out as a phone number or e-mail: contact stays inside the platform.
/// </summary>
public sealed record BookingThreadDto(
    Guid BookingId,
    Guid ShortStayListingId,
    string ListingTitle,
    string OtherPartyName,
    string OtherPartyRole,
    IReadOnlyList<BookingMessageDto> Messages);

/// <summary>Who may talk about a booking: its guest and the owner of the listing. Anyone else gets a 404, so a booking id reveals nothing.</summary>
internal static class BookingParty
{
    public const string RoleGuest = "Guest";
    public const string RoleHost = "Host";

    public static async Task<(Booking Booking, ShortStayListing Listing, Guid Other, string OtherRole)> ResolveAsync(
        IBookingRepository bookings, Guid bookingId, Guid userId, CancellationToken ct)
    {
        var booking = await bookings.GetByIdWithListingAsync(bookingId, ct);
        var listing = booking?.Unit?.RoomType.ShortStayListing;
        if (booking is null || listing is null || booking.IsDeleted)
            throw new NotFoundException("Booking was not found.");

        if (userId == booking.GuestId)
            return (booking, listing, listing.OwnerId, RoleHost);
        if (userId == listing.OwnerId)
            return (booking, listing, booking.GuestId, RoleGuest);

        throw new NotFoundException("Booking was not found.");
    }
}

public sealed record GetBookingThreadQuery(Guid BookingId, Guid UserId) : IRequest<BookingThreadDto>;

public sealed class GetBookingThreadQueryHandler : IRequestHandler<GetBookingThreadQuery, BookingThreadDto>
{
    private readonly IBookingRepository _bookings;
    private readonly IBookingMessageRepository _messages;
    private readonly IUserDirectoryReadService _users;
    private readonly IUnitOfWork _uow;

    public GetBookingThreadQueryHandler(
        IBookingRepository bookings, IBookingMessageRepository messages, IUserDirectoryReadService users, IUnitOfWork uow)
    {
        _bookings = bookings;
        _messages = messages;
        _users = users;
        _uow = uow;
    }

    public async Task<BookingThreadDto> Handle(GetBookingThreadQuery request, CancellationToken ct)
    {
        var (booking, listing, other, otherRole) = await BookingParty.ResolveAsync(_bookings, request.BookingId, request.UserId, ct);

        var thread = await _messages.GetThreadAsync(booking.Id, ct);

        // Opening the thread reads what the other side wrote.
        var now = DateTime.UtcNow;
        var changed = false;
        foreach (var m in thread.Where(m => m.ReceiverUserId == request.UserId && m.ReadAt is null))
        {
            m.MarkRead(now);
            changed = true;
        }
        if (changed) await _uow.SaveChangesAsync(ct);

        var name = (await _users.GetActiveByIdAsync(other, ct))?.DisplayName;

        return new BookingThreadDto(
            booking.Id, listing.Id, listing.Title, name ?? string.Empty, otherRole,
            thread.Select(m => new BookingMessageDto(m.Id, m.SenderUserId, m.SenderUserId == request.UserId, m.Body, m.CreatedAt, m.ReadAt)).ToList());
    }
}

public sealed record SendBookingMessageCommand(Guid BookingId, Guid UserId, string? Body, string? IpAddress = null) : IRequest<BookingMessageDto>;

public sealed class SendBookingMessageCommandHandler : IRequestHandler<SendBookingMessageCommand, BookingMessageDto>
{
    public const string AuditThreadStarted = "ShortStayBookingMessageThreadStarted";

    private readonly IBookingRepository _bookings;
    private readonly IBookingMessageRepository _messages;
    private readonly IUserDirectoryReadService _users;
    private readonly IUnitOfWork _uow;
    private readonly INotificationService _notifications;
    private readonly IAuditLogService _audit;
    private readonly ILogger<SendBookingMessageCommandHandler> _logger;

    public SendBookingMessageCommandHandler(
        IBookingRepository bookings, IBookingMessageRepository messages, IUserDirectoryReadService users,
        IUnitOfWork uow, INotificationService notifications, IAuditLogService audit,
        ILogger<SendBookingMessageCommandHandler> logger)
    {
        _bookings = bookings;
        _messages = messages;
        _users = users;
        _uow = uow;
        _notifications = notifications;
        _audit = audit;
        _logger = logger;
    }

    public async Task<BookingMessageDto> Handle(SendBookingMessageCommand request, CancellationToken ct)
    {
        var (booking, listing, receiverId, _) = await BookingParty.ResolveAsync(_bookings, request.BookingId, request.UserId, ct);

        var now = DateTime.UtcNow;

        // Same limits as listing messages: a burst cap and a daily cap per (sender, booking).
        if (await _messages.CountSentSinceAsync(booking.Id, request.UserId, now - MessagingLimits.BurstWindow, ct)
            >= MessagingLimits.MaxMessagesPerBurstWindow)
        {
            throw new TooManyRequestsException(
                "أرسلت رسائل كثيرة عن هذا الحجز خلال وقت قصير. انتظر بضع دقائق ثم تابع.",
                "MESSAGE_RATE_LIMIT", MessagingLimits.BurstWindow);
        }

        if (await _messages.CountSentSinceAsync(booking.Id, request.UserId, now - MessagingLimits.DailyWindow, ct)
            >= MessagingLimits.MaxMessagesPerDay)
        {
            throw new TooManyRequestsException(
                "بلغت الحد اليومي للرسائل عن هذا الحجز. حاول مرة أخرى غداً.", "MESSAGE_DAILY_LIMIT", TimeSpan.FromHours(1));
        }

        var alreadyNotified = await _messages.HasRecentUnreadAsync(
            booking.Id, request.UserId, receiverId, now - MessagingLimits.NotificationCoalesceWindow, ct);
        var first = !await _messages.AnyAsync(booking.Id, ct);

        // A DomainException (empty or too long) reaches the client as a 4xx with its Arabic sentence, like the other short-stay commands.
        var message = BookingMessage.Create(booking.Id, request.UserId, receiverId, request.Body, now);

        await _messages.AddAsync(message, ct);
        await _uow.SaveChangesAsync(ct);

        // Non-critical from here on: the message is stored.
        try
        {
            if (first)
            {
                await _audit.LogAsync(request.UserId, AuditThreadStarted, request.IpAddress,
                    newValue: $"booking={booking.Id:N};listing={listing.Id:N};to={receiverId:N}", ct: ct);
            }

            if (!alreadyNotified)
            {
                var senderName = (await _users.GetActiveByIdAsync(request.UserId, ct))?.DisplayName ?? "مستخدم";
                await _notifications.NotifyShortStayBookingUpdateAsync(
                    receiverId, booking.Id, listing.Title,
                    NotificationType.ShortStayBookingMessage,
                    NotificationText.Of(NotificationKeys.ShortStayBookingMessageDetail, ("title", listing.Title), ("name", senderName)), ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Booking message side effects failed. BookingId={BookingId}, MessageId={MessageId}", booking.Id, message.Id);
        }

        return new BookingMessageDto(message.Id, message.SenderUserId, true, message.Body, message.CreatedAt, message.ReadAt);
    }
}
