namespace HudhudNestApi.Application.Ai;

/// <summary>
/// Settings of Hudhud AI (config section "HudhudAi"). Safe defaults: the feature is OFF until
/// <see cref="Enabled"/> is set on the server, and no language model is configured, so nothing is ever sent to
/// any outside service. Turning <see cref="Enabled"/> off is the emergency stop and needs no deployment.
/// </summary>
public sealed class HudhudAiOptions
{
    public const string SectionName = "HudhudAi";

    /// <summary>Master switch. Off: every /api/ai endpoint except status answers 503 AI_DISABLED.</summary>
    public bool Enabled { get; set; }

    /// <summary>Off: only signed-in users can use the assistant.</summary>
    public bool GuestsEnabled { get; set; } = true;

    /// <summary>Messages a guest (keyed hash of address and browser) may send per UTC day.</summary>
    public int GuestMessagesPerDay { get; set; } = 5;

    /// <summary>Messages a signed-in user may send per UTC day.</summary>
    public int UserMessagesPerDay { get; set; } = 30;

    /// <summary>Messages a signed-in user may send per calendar month (UTC).</summary>
    public int UserMessagesPerMonth { get; set; } = 300;

    /// <summary>Longest message accepted, in characters.</summary>
    public int MaxMessageCharacters { get; set; } = 1000;

    /// <summary>Days a conversation is kept after its last message.</summary>
    public int ConversationRetentionDays { get; set; } = 30;

    /// <summary>Days usage counters are kept (numbers only).</summary>
    public int UsageRetentionDays { get; set; } = 90;

    /// <summary>Listing cards in one answer.</summary>
    public int ResultCards { get; set; } = 5;

    /// <summary>
    /// Key for hashing a guest's address before it is used as a quota key, so no raw IP address is stored.
    /// Empty: a random key per process is used (guest counters then restart with the process).
    /// </summary>
    public string? GuestHashKey { get; set; }

    /// <summary>
    /// "None" (default): no language model; the rule-based understanding is used. "OpenAiCompatible": a self-hosted
    /// open-weight model behind an OpenAI-compatible endpoint (llama.cpp server), configured under "HudhudAi:Model".
    /// Paid hosted providers are refused at start-up, and there is never a fallback to one.
    /// </summary>
    public string ModelProvider { get; set; } = "None";

    /// <summary>
    /// When the language model is asked (only if a model is configured and healthy; rules are the fallback in every mode):
    /// "Off" (default) never; "WhenUnclear" only when the rules cannot understand the message;
    /// "Primary" for every message.
    /// </summary>
    public string ModelMode { get; set; } = AiModelModes.Off;
}

public static class AiModelModes
{
    public const string Off = "Off";
    public const string WhenUnclear = "WhenUnclear";
    public const string Primary = "Primary";
}
