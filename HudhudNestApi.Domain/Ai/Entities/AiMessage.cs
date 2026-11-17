namespace HudhudNestApi.Domain.Ai.Entities;

public enum AiMessageRole
{
    User = 1,
    Assistant = 2
}

public enum AiMessageStatus
{
    Ok = 1,
    Failed = 2
}

/// <summary>
/// One message of an <see cref="AiConversation"/>. <see cref="PayloadJson"/> holds what the answer was built from
/// (the understood filter and the ids of the listings shown), never a copy of listing data: an old conversation
/// reloads its cards from the live listings, so a listing that was withdrawn or deleted is not shown again.
/// </summary>
public sealed class AiMessage
{
    public const int MaxContentLength = 4000;
    public const int MaxPayloadLength = 16000;

    private AiMessage() { }

    public Guid Id { get; private set; }

    public Guid ConversationId { get; private set; }

    public AiMessageRole Role { get; private set; }

    public string Content { get; private set; } = string.Empty;

    public string? PayloadJson { get; private set; }

    public AiMessageStatus Status { get; private set; }

    /// <summary>The client's id for a user message, so a retried request is answered once.</summary>
    public Guid? ClientMessageId { get; private set; }

    /// <summary>Thumbs up (+1) or down (-1) given by the owner to an assistant message.</summary>
    public short? Rating { get; private set; }

    public DateTime CreatedAt { get; private set; }

    internal static AiMessage Create(
        Guid conversationId,
        AiMessageRole role,
        string content,
        string? payloadJson,
        AiMessageStatus status,
        Guid? clientMessageId,
        DateTime nowUtc)
    {
        var text = content ?? string.Empty;
        if (text.Length > MaxContentLength)
            text = text[..MaxContentLength];

        return new AiMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            Role = role,
            Content = text,
            PayloadJson = payloadJson is { Length: > MaxPayloadLength } ? null : payloadJson,
            Status = status,
            ClientMessageId = clientMessageId,
            CreatedAt = nowUtc
        };
    }

    /// <summary>Only an assistant answer can be rated; the rating is -1 or +1.</summary>
    public bool TryRate(short rating)
    {
        if (Role != AiMessageRole.Assistant || (rating != 1 && rating != -1))
            return false;
        Rating = rating;
        return true;
    }
}
