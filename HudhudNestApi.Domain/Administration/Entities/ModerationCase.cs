using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Administration.Entities;

/// <summary>
/// One item in the review queue. It never hides anything: a listing with an open case stays published, and "published"
/// never means "approved". The case holds no governorate of its own; its resource's row decides who may see it.
/// </summary>
public sealed class ModerationCase
{
    private ModerationCase() { }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid? PropertyId { get; private set; }
    public Guid? ShortStayListingId { get; private set; }
    public Guid? AgencyId { get; private set; }
    public Guid? ServiceProviderId { get; private set; }
    public string Trigger { get; private set; } = string.Empty;
    public ModerationCaseStatus Status { get; private set; }
    public string? CentralReason { get; private set; }
    public ModerationRiskTier RiskTier { get; private set; }
    public int RiskScore { get; private set; }

    /// <summary>JSON array of {code, points}: why the case has this score.</summary>
    public string RiskSignals { get; private set; } = "[]";
    public string RulesVersion { get; private set; } = string.Empty;
    public DateTime DueAt { get; private set; }
    public Guid? AssignedToUserId { get; private set; }
    public Guid? DecisionId { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? ClosedAt { get; private set; }

    public AdministrativeTarget Target =>
        PropertyId is { } p ? new(AdministrativeResourceType.Property, p)
        : ShortStayListingId is { } s ? new(AdministrativeResourceType.ShortStay, s)
        : AgencyId is { } a ? new(AdministrativeResourceType.Agency, a)
        : new(AdministrativeResourceType.ServiceProvider, ServiceProviderId ?? Guid.Empty);

    public static ModerationCase Open(
        AdministrativeTarget target, string trigger, ModerationRiskTier tier, int score, string signalsJson,
        string rulesVersion, DateTime dueAt, DateTime utcNow)
    {
        target.EnsureSupported();
        return new ModerationCase
        {
            PropertyId = target.PropertyId,
            ShortStayListingId = target.ShortStayListingId,
            AgencyId = target.AgencyId,
            ServiceProviderId = target.ServiceProviderId,
            Trigger = trigger,
            Status = ModerationCaseStatus.Open,
            RiskTier = tier,
            RiskScore = score,
            RiskSignals = signalsJson,
            RulesVersion = rulesVersion,
            DueAt = dueAt,
            CreatedAt = utcNow,
        };
    }

    public bool IsOpen => Status is ModerationCaseStatus.Open or ModerationCaseStatus.InReview or ModerationCaseStatus.Referred;

    /// <summary>Never lowers a score a reviewer may already have seen, and never moves the deadline later.</summary>
    public void Raise(ModerationRiskTier tier, int score, string signalsJson, DateTime dueAt)
    {
        if (!IsOpen || score <= RiskScore) return;
        RiskTier = tier;
        RiskScore = score;
        RiskSignals = signalsJson;
        if (dueAt < DueAt) DueAt = dueAt;
    }

    public void Start(Guid reviewerId)
    {
        if (Status != ModerationCaseStatus.Open)
            throw new InvalidStateTransitionException("The case is already taken or closed.", "CASE_ALREADY_TAKEN");
        Status = ModerationCaseStatus.InReview;
        AssignedToUserId = reviewerId;
    }

    public void Refer(string reasonCode)
    {
        if (Status is not (ModerationCaseStatus.Open or ModerationCaseStatus.InReview))
            throw new InvalidStateTransitionException("The case cannot be referred now.", "CASE_STATE");
        Status = ModerationCaseStatus.Referred;
        CentralReason = reasonCode;
        AssignedToUserId = null;
    }

    public void Decide(Guid decisionId, DateTime utcNow)
    {
        if (!IsOpen)
            throw new InvalidStateTransitionException("The case is already closed.", "CASE_STATE");
        Status = ModerationCaseStatus.Decided;
        DecisionId = decisionId;
        ClosedAt = utcNow;
    }

    public void Cancel(DateTime utcNow)
    {
        if (Status != ModerationCaseStatus.Open) return;
        Status = ModerationCaseStatus.Cancelled;
        ClosedAt = utcNow;
    }

    /// <summary>The assignment of the reviewer ended: the case goes back to the queue, its content unchanged.</summary>
    public void Unassign()
    {
        AssignedToUserId = null;
        if (Status == ModerationCaseStatus.InReview) Status = ModerationCaseStatus.Open;
    }
}
