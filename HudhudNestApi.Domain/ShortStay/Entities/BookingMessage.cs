using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.ShortStay.Entities;

/// <summary>
/// One message between the guest of a short-stay booking and the host of the listing, written about that
/// booking. Append-only: a sent message is never edited (the thread is also the record of what was agreed);
/// only ReadAt is stamped when the other side opens it. Messages about sale/rent listings live in
/// <c>Message</c>, which is tied to the Properties table; a short-stay listing is its own aggregate, so its
/// conversations hang off the booking instead.
/// </summary>
public sealed class BookingMessage : BaseEntity
{
    public const int MaxBodyLength = 1000;

    private BookingMessage() { }

    public Guid BookingId { get; private set; }
    public Guid SenderUserId { get; private set; }
    public Guid ReceiverUserId { get; private set; }
    public string Body { get; private set; } = string.Empty;

    /// <summary>When the receiver opened the thread after this message was sent.</summary>
    public DateTime? ReadAt { get; private set; }

    public static BookingMessage Create(
        Guid bookingId, Guid senderUserId, Guid receiverUserId, string? body, DateTime utcNow)
    {
        if (bookingId == Guid.Empty || senderUserId == Guid.Empty || receiverUserId == Guid.Empty)
            throw new DomainException("الرسالة بلا حجز أو مرسل أو مستلم.");

        if (senderUserId == receiverUserId)
            throw new DomainException("لا يمكنك مراسلة نفسك.");

        var text = body?.Trim();
        if (string.IsNullOrEmpty(text))
            throw new DomainException("اكتب رسالتك أولًا.");

        if (text.Length > MaxBodyLength)
            throw new DomainException($"الرسالة أطول من {MaxBodyLength} حرفًا.");

        return new BookingMessage
        {
            BookingId = bookingId,
            SenderUserId = senderUserId,
            ReceiverUserId = receiverUserId,
            Body = text,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public void MarkRead(DateTime utcNow)
    {
        if (ReadAt is not null) return;
        ReadAt = utcNow;
        UpdatedAt = utcNow;
    }
}
