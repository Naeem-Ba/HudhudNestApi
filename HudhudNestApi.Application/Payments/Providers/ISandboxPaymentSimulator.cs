namespace HudhudNestApi.Application.Payments.Providers;

public enum SandboxOutcome
{
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>
/// Development / staging only. Plays the part of the sandbox provider's server: it builds a correctly SIGNED notification
/// and pushes it through the normal webhook pipeline, so the sandbox exercises exactly the code a real provider would.
/// It never changes an order directly. Refused outright in Production.
/// </summary>
public interface ISandboxPaymentSimulator
{
    Task<WebhookReceiveResult> SimulateAsync(Guid userId, Guid orderId, SandboxOutcome outcome, CancellationToken ct = default);
}

public sealed record WebhookReceiveResult(string Outcome);
