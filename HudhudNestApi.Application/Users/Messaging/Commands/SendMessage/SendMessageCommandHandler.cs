using MediatR;
using HudhudNestApi.Application.Growth;
using HudhudNestApi.Domain.Growth.Entities;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Application.Users.Messaging;
using HudhudNestApi.Application.Users.Messaging.DTOs;
using HudhudNestApi.Application.Users.Messaging.Interfaces;
using HudhudNestApi.Domain.Messaging.Entities;

namespace HudhudNestApi.Application.Users.Messaging.Commands.SendMessage;

public sealed class SendMessageCommandHandler
    : IRequestHandler<SendMessageCommand, MessageDto>
{
    private readonly ICurrentUserService _currentUser;
    private readonly IPropertyRepository _properties;
    private readonly IUserDirectoryReadService _userDirectory;
    private readonly IMessageRepository _messages;
    private readonly IUnitOfWork _uow;
    private readonly INotificationService _notifications;
    private readonly IAgencyRepository _agencies;
    private readonly ILogger<SendMessageCommandHandler> _logger;
    private readonly IGrowthEventRecorder _growth;

    public SendMessageCommandHandler(
        ICurrentUserService currentUser,
        IPropertyRepository properties,
        IUserDirectoryReadService userDirectory,
        IMessageRepository messages,
        IUnitOfWork uow,
        INotificationService notifications,
        IAgencyRepository agencies,
        ILogger<SendMessageCommandHandler> logger,
        IGrowthEventRecorder? growth = null)
    {
        _growth = growth ?? NullGrowthEventRecorder.Instance;
        _currentUser = currentUser;
        _properties = properties;
        _userDirectory = userDirectory;
        _messages = messages;
        _uow = uow;
        _notifications = notifications;
        _agencies = agencies;
        _logger = logger;
    }

    public async Task<MessageDto> Handle(
        SendMessageCommand request,
        CancellationToken cancellationToken)
    {
        var senderId =
            _currentUser.UserId
            ?? throw new UnauthorizedAccessException(
                "Authentication is required to send messages.");

        var property =
            await _properties.GetByIdWithDetailsAsync(
                request.PropertyId,
                cancellationToken);

        if (property is null)
        {
            throw new NotFoundException(
                "Property was not found.");
        }

        // A draft or switched-off listing is invisible to everyone but its owner (GET returns 404);
        // writing to its owner would reveal that it exists and notify them (QA Phase 12, P12-D04).
        if (senderId != property.OwnerId && !property.IsPublished)
        {
            throw new NotFoundException(
                "Property was not found.");
        }

        Guid receiverId;

        if (senderId != property.OwnerId)
        {
            /*
             * A visitor can only contact the property owner.
             */
            receiverId =
                property.OwnerId;
        }
        else
        {
            /*
             * The owner must explicitly select the user
             * being answered.
             */
            if (!request.ReceiverId.HasValue ||
                request.ReceiverId.Value == Guid.Empty)
            {
                throw new ValidationException(
                [
                    new FluentValidation.Results.ValidationFailure(
                        nameof(request.ReceiverId),
                        "ReceiverId is required when the property owner replies.")
                ]);
            }

            receiverId =
                request.ReceiverId.Value;

            var conversationExists =
                await _messages.ConversationExistsAsync(
                    property.Id,
                    senderId,
                    receiverId,
                    cancellationToken);

            if (!conversationExists)
            {
                throw new ForbiddenException(
                    "The property owner can only reply to an existing conversation.");
            }
        }

        if (receiverId == senderId)
        {
            throw new ValidationException(
            [
                new FluentValidation.Results.ValidationFailure(
                    nameof(request.ReceiverId),
                    "You cannot send a message to yourself.")
            ]);
        }

        /*
         * The read boundary guarantees that the receiver
         * represents an active, non-deleted identity.
         */
        var receiver =
            await _userDirectory.GetActiveByIdAsync(
                receiverId,
                cancellationToken);

        if (receiver is null)
        {
            throw new NotFoundException(
                "Receiver was not found.");
        }

        var now =
            DateTime.UtcNow;

        // One visitor could send dozens of messages a minute to one owner, each raising a notification
        // (QA Phase 8, P8-D07). Counted per (sender, listing); the daily cap is the backstop for a slow drip.
        var inBurst = await _messages.CountSentAboutPropertySinceAsync(
            property.Id, senderId, now - MessagingLimits.BurstWindow, cancellationToken);

        if (inBurst >= MessagingLimits.MaxMessagesPerBurstWindow)
        {
            throw new TooManyRequestsException(
                "أرسلت رسائل كثيرة عن هذا الإعلان خلال وقت قصير. انتظر بضع دقائق ثم تابع.",
                "MESSAGE_RATE_LIMIT",
                MessagingLimits.BurstWindow);
        }

        var today = await _messages.CountSentAboutPropertySinceAsync(
            property.Id, senderId, now - MessagingLimits.DailyWindow, cancellationToken);

        if (today >= MessagingLimits.MaxMessagesPerDay)
        {
            throw new TooManyRequestsException(
                "بلغت الحد اليومي للرسائل عن هذا الإعلان. حاول مرة أخرى غداً.",
                "MESSAGE_DAILY_LIMIT",
                TimeSpan.FromHours(1));
        }

        // The receiver has already been pointed at this conversation by an earlier unread message: a new
        // push for every line of a burst only teaches them to mute the app.
        var receiverAlreadyNotified = await _messages.HasRecentUnreadAsync(
            property.Id, senderId, receiverId, now - MessagingLimits.NotificationCoalesceWindow, cancellationToken);

        var message =
            new Message
            {
                Content =
                    request.Content.Trim(),

                PropertyId =
                    property.Id,

                SenderId =
                    senderId,

                ReceiverId =
                    receiverId,

                IsRead =
                    false,

                CreatedAt =
                    now,

                UpdatedAt =
                    now
            };

        await _messages.AddAsync(
            message,
            cancellationToken);

        await _uow.SaveChangesAsync(
            cancellationToken);

        // Growth engine P4: the first time a visitor writes to an advertiser about a listing.
        if (senderId != property.OwnerId)
        {
            await _growth.RecordAsync(
                GrowthEventNames.ContactStarted,
                $"contact_started:{senderId:N}:{property.Id:N}",
                senderId,
                property.Id,
                ct: cancellationToken);
        }

        var sender =
            await _userDirectory.GetActiveByIdAsync(
                senderId,
                cancellationToken);

        var senderDisplayName =
            sender?.DisplayName
            ?? "مستخدم";

        // P25-D02: an open conversation page refreshes even when the push below is coalesced.
        await _notifications.PushMessageReceivedAsync(
            receiverId,
            senderId,
            message.Id,
            property.Id,
            cancellationToken);

        /*
         * Notification delivery is non-critical:
         * message persistence has already succeeded.
         */
        try
        {
            if (!receiverAlreadyNotified)
            {
                await _notifications.NotifyNewMessageAsync(
                    recipientId:
                        receiverId,

                    senderId:
                        senderId,

                    senderName:
                        senderDisplayName,

                    messageId:
                        message.Id,

                    propertyId:
                        property.Id,

                    ct:
                        cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,

                "Failed to create/send message notification. " +
                "MessageId={MessageId}, PropertyId={PropertyId}, " +
                "SenderId={SenderId}, ReceiverId={ReceiverId}",

                message.Id,
                property.Id,
                senderId,
                receiverId);
        }

        /*
         * Agency awareness: when a CUSTOMER writes about a listing published by an agency member,
         * the agency owner is told that it happened. The message itself is not redirected (the
         * publisher stays the receiver) and its content is not copied. Skipped when the owner
         * already is the receiver (the owner published the listing). Also non-critical.
         */
        if (!receiverAlreadyNotified && senderId != property.OwnerId && property.AgencyId is { } agencyId)
        {
            try
            {
                var agency = await _agencies.GetByIdAsync(agencyId, cancellationToken);
                if (agency is { IsDeleted: false } &&
                    agency.OwnerUserId != receiverId &&
                    agency.OwnerUserId != senderId)
                {
                    await _notifications.NotifyAgencyMemberInquiryAsync(
                        recipientId: agency.OwnerUserId,
                        messageId: message.Id,
                        propertyId: property.Id,
                        propertyTitle: property.Title,
                        agencyName: agency.Name,
                        customerName: senderDisplayName,
                        memberName: receiver.DisplayName,
                        ct: cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to create agency inquiry notification. " +
                    "MessageId={MessageId}, PropertyId={PropertyId}, AgencyId={AgencyId}",
                    message.Id,
                    property.Id,
                    agencyId);
            }
        }

        return new MessageDto
        {
            Id =
                message.Id,

            PropertyId =
                message.PropertyId,

            SenderId =
                message.SenderId,

            ReceiverId =
                message.ReceiverId,

            SenderDisplayName =
                senderDisplayName,

            Content =
                message.Content,

            IsRead =
                message.IsRead,

            ReadAt =
                message.ReadAt,

            CreatedAt =
                message.CreatedAt
        };
    }
}