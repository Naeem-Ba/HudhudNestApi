using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Administration.Entities;

/// <summary>
/// The record of one administrative decision, central or provincial. Append-only: a database trigger refuses UPDATE and
/// DELETE. It is written in the same transaction as its effect, so neither can exist without the other. It carries ids,
/// codes and states only; free text lives in <see cref="AdministrativeDecisionReason"/>, which can be redacted.
/// </summary>
public sealed class AdministrativeDecision
{
    private AdministrativeDecision() { }

    public Guid Id { get; private set; } = Guid.NewGuid();

    /// <summary>Database sequence; shown to people as <see cref="ReferenceNumber"/>.</summary>
    public long Number { get; private set; }
    public string ReferenceNumber => $"RD-{Number:D6}";

    public DateTime OccurredAt { get; private set; }

    /// <summary>No foreign key on purpose: removing an account must not touch or block the record. Empty for the system.</summary>
    public Guid ActorUserId { get; private set; }
    public string ActorRole { get; private set; } = string.Empty;
    public Guid? ActorAssignmentId { get; private set; }

    /// <summary>Null means central.</summary>
    public int? ScopeGovernorateId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public AdministrativeResourceType ResourceType { get; private set; }
    public Guid ResourceId { get; private set; }

    /// <summary>Snapshot for the record. Never used to authorise a later change.</summary>
    public int? ResourceGovernorateId { get; private set; }
    public string PreviousState { get; private set; } = "{}";
    public string NewState { get; private set; } = "{}";
    public string ReasonCode { get; private set; } = string.Empty;
    public string CorrelationId { get; private set; } = string.Empty;
    public DecisionSource Source { get; private set; }
    public Guid? CaseId { get; private set; }
    public Guid? OverridesDecisionId { get; private set; }
    public Guid? IdempotencyKey { get; private set; }

    /// <summary>SHA-256 of the request the key was first used for; the same key with another request is refused.</summary>
    public string? RequestHash { get; private set; }

    /// <param name="id">Chosen before the effect is applied, so the effect's own rows can point at the decision.</param>
    public static AdministrativeDecision Record(
        Guid id, Guid actorUserId, string actorRole, Guid? assignmentId, int? scopeGovernorateId,
        string action, AdministrativeResourceType resourceType, Guid resourceId, int? resourceGovernorateId,
        string previousState, string newState, string reasonCode, string correlationId, DecisionSource source,
        DateTime utcNow, Guid? caseId = null, Guid? overridesDecisionId = null,
        Guid? idempotencyKey = null, string? requestHash = null)
    {
        if (string.IsNullOrWhiteSpace(action) || string.IsNullOrWhiteSpace(reasonCode) || resourceId == Guid.Empty || id == Guid.Empty)
            throw new DomainException("A decision needs an action, a resource and a reason code.");
        if ((idempotencyKey is null) != (requestHash is null))
            throw new DomainException("An idempotency key is stored together with its request hash.");

        return new AdministrativeDecision
        {
            Id = id,
            OccurredAt = utcNow,
            ActorUserId = actorUserId,
            ActorRole = actorRole,
            ActorAssignmentId = assignmentId,
            ScopeGovernorateId = scopeGovernorateId,
            Action = action,
            ResourceType = resourceType,
            ResourceId = resourceId,
            ResourceGovernorateId = resourceGovernorateId,
            PreviousState = previousState,
            NewState = newState,
            ReasonCode = reasonCode,
            CorrelationId = correlationId.Length > 128 ? correlationId[..128] : correlationId,
            Source = source,
            CaseId = caseId,
            OverridesDecisionId = overridesDecisionId,
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
        };
    }
}

/// <summary>The free text of a decision, kept apart so it can be erased by a legal order without touching the decision.</summary>
public sealed class AdministrativeDecisionReason
{
    public const int MaxLength = 1000;

    private AdministrativeDecisionReason() { }

    public Guid DecisionId { get; private set; }
    public string? ReasonText { get; private set; }
    public DateTime? RedactedAt { get; private set; }

    public static AdministrativeDecisionReason For(Guid decisionId, string text) =>
        new() { DecisionId = decisionId, ReasonText = text.Length > MaxLength ? text[..MaxLength] : text };
}
