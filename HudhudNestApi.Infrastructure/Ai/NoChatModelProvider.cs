using HudhudNestApi.Application.Ai.Models;

namespace HudhudNestApi.Infrastructure.Ai;

/// <summary>
/// Stage 0: no language model is connected. The assistant answers with its rule-based understanding only.
/// There is deliberately no paid provider behind this interface and no automatic fallback to one.
/// </summary>
public sealed class NoChatModelProvider : IChatModelProvider
{
    public string Name => "None";

    public bool IsAvailable => false;

    public Task<ChatResult> CompleteAsync(ChatRequest request, CancellationToken ct)
        => Task.FromResult(ChatResult.Fail(ChatFailureKind.Disabled));
}
