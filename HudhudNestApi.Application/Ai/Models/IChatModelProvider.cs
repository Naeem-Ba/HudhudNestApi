namespace HudhudNestApi.Application.Ai.Models;

public enum ChatFailureKind
{
    /// <summary>Network error or 5xx: the same read-only request may be tried once more.</summary>
    Transient = 1,

    /// <summary>The model rejected the input or the configuration: retrying will not help.</summary>
    Permanent = 2,

    /// <summary>The model host is busy (all slots taken).</summary>
    Overloaded = 3,

    Timeout = 4,

    /// <summary>No model is configured.</summary>
    Disabled = 5
}

public sealed record ChatMessage(string Role, string Content);

/// <summary>
/// One request to a language model. <see cref="JsonSchema"/> asks the model host to constrain its output to that
/// schema (structured extraction). Callers never put passwords, codes, tokens, contact details or exact
/// coordinates of hidden locations into <see cref="Messages"/>.
/// </summary>
public sealed record ChatRequest(
    IReadOnlyList<ChatMessage> Messages,
    int MaxOutputTokens,
    string? JsonSchema = null);

public sealed record ChatUsage(int InputTokens, int OutputTokens, TimeSpan Latency, string Model);

public sealed record ChatResult(string? Text, ChatUsage? Usage, ChatFailureKind? Failure)
{
    public static ChatResult Fail(ChatFailureKind kind) => new(null, null, kind);
}

/// <summary>
/// The only seam to a language model. Implementations live in Infrastructure, are reached only from the API
/// (never from a browser or app), must not log message content or keys, and are self-hosted open-weight models
/// by policy: paid providers are not configured and the service never falls back to one.
/// </summary>
public interface IChatModelProvider
{
    /// <summary>Short stable identifier, e.g. "none" or "local". Never an endpoint or a key.</summary>
    string Name { get; }

    /// <summary>False when no model is configured or the host failed its last health check.</summary>
    bool IsAvailable { get; }

    Task<ChatResult> CompleteAsync(ChatRequest request, CancellationToken ct);
}
