namespace HudhudNestApi.Domain.Ai.Entities;

/// <summary>
/// One Hudhud AI conversation of a signed-in user. Guests have no stored conversations: their short context
/// travels with each request and nothing of it is kept on the server.
/// </summary>
public sealed class AiConversation
{
    public const int MaxTitleLength = 120;

    private readonly List<AiMessage> _messages = new();

    private AiConversation() { }

    public Guid Id { get; private set; }

    /// <summary>The owning account. Every read and delete is filtered by it.</summary>
    public Guid UserAccountId { get; private set; }

    public string? Title { get; private set; }

    /// <summary>"ar", "de", "en" or "tr": the interface language when the conversation started.</summary>
    public string Language { get; private set; } = "ar";

    public int MessageCount { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public DateTime LastMessageAt { get; private set; }

    /// <summary>Retention: the conversation is deleted after this moment (pushed forward by each new message).</summary>
    public DateTime ExpiresAt { get; private set; }

    public IReadOnlyCollection<AiMessage> Messages => _messages;

    public static AiConversation Start(Guid userAccountId, string language, DateTime nowUtc, TimeSpan retention)
    {
        if (userAccountId == Guid.Empty)
            throw new ArgumentException("A conversation needs an owner.", nameof(userAccountId));

        return new AiConversation
        {
            Id = Guid.NewGuid(),
            UserAccountId = userAccountId,
            Language = language,
            CreatedAt = nowUtc,
            LastMessageAt = nowUtc,
            ExpiresAt = nowUtc.Add(retention)
        };
    }

    /// <summary>Records an exchange: the user's message and the assistant's answer, saved together.</summary>
    public (AiMessage User, AiMessage Assistant) AddExchange(
        string userText,
        Guid? clientMessageId,
        string assistantText,
        string? assistantPayloadJson,
        AiMessageStatus assistantStatus,
        DateTime nowUtc,
        TimeSpan retention)
    {
        var user = AiMessage.Create(Id, AiMessageRole.User, userText, null, AiMessageStatus.Ok, clientMessageId, nowUtc);
        // One microsecond later (PostgreSQL keeps microseconds, so a single tick would be lost) so that
        // ordering by time stays stable even when both rows share a clock reading.
        var assistant = AiMessage.Create(Id, AiMessageRole.Assistant, assistantText, assistantPayloadJson, assistantStatus, null, nowUtc.AddMicroseconds(1));
        _messages.Add(user);
        _messages.Add(assistant);

        Title ??= BuildTitle(userText);
        MessageCount += 2;
        LastMessageAt = nowUtc;
        ExpiresAt = nowUtc.Add(retention);
        return (user, assistant);
    }

    private static string BuildTitle(string text)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= MaxTitleLength ? flat : flat[..(MaxTitleLength - 1)] + "…";
    }
}
