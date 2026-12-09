using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Leads;

/// <summary>
/// The link between one <see cref="PublicLead"/> and one office. All office-private state lives here (status, notes,
/// when it was opened), so an office can never see another office's handling of the same lead.
/// </summary>
public sealed class LeadAssignment : AuditableEntity
{
    private LeadAssignment() { }

    public Guid LeadId { get; private set; }
    public Guid AgencyId { get; private set; }

    public LeadAssignmentStatus Status { get; private set; } = LeadAssignmentStatus.New;
    public LeadMatchLevel MatchLevel { get; private set; }

    /// <summary>Position in this round's ranking (1 = best).</summary>
    public int Rank { get; private set; }

    /// <summary>The distribution round that created this assignment (1 at submit).</summary>
    public int Round { get; private set; }

    public DateTime? ViewedAt { get; private set; }
    public Guid? ViewedByUserId { get; private set; }

    /// <summary>First time the office reached Contacted or beyond; the response-time measure.</summary>
    public DateTime? FirstContactedAt { get; private set; }

    public DateTime? ClosedAt { get; private set; }

    /// <summary>First time the office reported the request as completed. Set once; an office cannot move or clear it afterwards.</summary>
    public DateTime? CompletionReportedAt { get; private set; }

    public LeadContactOutcome LastOutcome { get; private set; }

    /// <summary>When the office was told. Null until the notification was stored; a sweep retries those.</summary>
    public DateTime? NotifiedAt { get; private set; }

    public int NotifyAttempts { get; private set; }

    /// <summary>Short reason of the last failed attempt, never a payload.</summary>
    public string? NotifyLastError { get; private set; }

    public static LeadAssignment Create(Guid leadId, Guid agencyId, LeadMatchLevel level, int rank, int round, Guid? actorUserId, DateTime utcNow)
        => new()
        {
            LeadId = leadId,
            AgencyId = agencyId,
            MatchLevel = level,
            Rank = rank,
            Round = round,
            CreatedByUserId = actorUserId,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };

    /// <summary>First opening by a member of the office. Later openings change nothing.</summary>
    public bool MarkViewed(Guid userId, DateTime utcNow)
    {
        if (ViewedAt is not null) return false;
        ViewedAt = utcNow;
        ViewedByUserId = userId;
        if (Status == LeadAssignmentStatus.New) Status = LeadAssignmentStatus.Viewed;
        UpdatedAt = utcNow;
        return true;
    }

    /// <summary>Moves to <paramref name="target"/>. New is never a target. Returns the previous status.</summary>
    public LeadAssignmentStatus ChangeStatus(LeadAssignmentStatus target, LeadContactOutcome outcome, Guid actorUserId, DateTime utcNow)
    {
        if (target == LeadAssignmentStatus.New)
            throw new DomainException("لا يمكن إرجاع الطلب إلى الحالة «جديد».");

        var previous = Status;
        if (previous == target && outcome == LeadContactOutcome.None) return previous;

        Status = target;
        if (outcome != LeadContactOutcome.None) LastOutcome = outcome;

        // Viewing is implied by acting on it.
        if (ViewedAt is null)
        {
            ViewedAt = utcNow;
            ViewedByUserId = actorUserId;
        }

        if (target is LeadAssignmentStatus.Contacted or LeadAssignmentStatus.InProgress or LeadAssignmentStatus.Completed)
            FirstContactedAt ??= utcNow;

        if (target == LeadAssignmentStatus.Completed) CompletionReportedAt ??= utcNow;

        ClosedAt = target is LeadAssignmentStatus.Completed or LeadAssignmentStatus.ClosedNoResult ? utcNow : null;
        UpdatedBy(actorUserId, utcNow);
        return previous;
    }

    /// <summary>True when the office can still change this assignment (the request is open and the office did not already finish).</summary>
    public bool IsOpen => Status is LeadAssignmentStatus.New or LeadAssignmentStatus.Viewed
        or LeadAssignmentStatus.Contacted or LeadAssignmentStatus.InProgress;

    /// <summary>
    /// The whole request was closed. Only an assignment the office still had open moves to <see cref="LeadAssignmentStatus.LeadClosed"/>;
    /// one the office already completed or closed keeps its own status. Returns the previous status, or null when nothing changed.
    /// The first-view and first-contact dates are never touched.
    /// </summary>
    public LeadAssignmentStatus? CloseWithLead(DateTime utcNow)
    {
        if (!IsOpen) return null;
        var previous = Status;
        Status = LeadAssignmentStatus.LeadClosed;
        ClosedAt = utcNow;
        UpdatedAt = utcNow;
        return previous;
    }

    /// <summary>An administrator reopened the request: the assignment returns to the furthest state its own dates show.</summary>
    public LeadAssignmentStatus? ReopenWithLead(DateTime utcNow)
    {
        if (Status != LeadAssignmentStatus.LeadClosed) return null;
        Status = FirstContactedAt is not null ? LeadAssignmentStatus.Contacted
            : ViewedAt is not null ? LeadAssignmentStatus.Viewed
            : LeadAssignmentStatus.New;
        ClosedAt = null;
        UpdatedAt = utcNow;
        return LeadAssignmentStatus.LeadClosed;
    }

    public void MarkNotified(DateTime utcNow)
    {
        NotifiedAt = utcNow;
        NotifyLastError = null;
        UpdatedAt = utcNow;
    }

    public void MarkNotifyFailed(string reason, DateTime utcNow)
    {
        NotifyAttempts++;
        NotifyLastError = reason.Length > 200 ? reason[..200] : reason;
        UpdatedAt = utcNow;
    }

    private void UpdatedBy(Guid actorUserId, DateTime utcNow)
    {
        UpdatedByUserId = actorUserId;
        UpdatedAt = utcNow;
    }
}

/// <summary>An office's private note on a lead. Never returned to another office, to the visitor or to the administrator list.</summary>
public sealed class LeadAssignmentNote : BaseEntity
{
    public const int TextMaxLength = 2000;

    private LeadAssignmentNote() { }

    public Guid AssignmentId { get; private set; }
    public Guid AuthorUserId { get; private set; }
    public string Text { get; private set; } = string.Empty;
    public LeadContactOutcome Outcome { get; private set; }

    public static LeadAssignmentNote Create(Guid assignmentId, Guid authorUserId, string text, LeadContactOutcome outcome, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("نص الملاحظة مطلوب.");
        return new LeadAssignmentNote
        {
            AssignmentId = assignmentId,
            AuthorUserId = authorUserId,
            Text = text.Trim(),
            Outcome = outcome,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }
}

/// <summary>Append-only history of an assignment's status.</summary>
public sealed class LeadStatusEvent : BaseEntity
{
    private LeadStatusEvent() { }

    public Guid AssignmentId { get; private set; }
    public LeadAssignmentStatus FromStatus { get; private set; }
    public LeadAssignmentStatus ToStatus { get; private set; }
    public LeadContactOutcome Outcome { get; private set; }
    public Guid? ActorUserId { get; private set; }

    public static LeadStatusEvent Create(Guid assignmentId, LeadAssignmentStatus from, LeadAssignmentStatus to, LeadContactOutcome outcome, Guid? actorUserId, DateTime utcNow)
        => new()
        {
            AssignmentId = assignmentId,
            FromStatus = from,
            ToStatus = to,
            Outcome = outcome,
            ActorUserId = actorUserId,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
}

/// <summary>An area an office says it covers besides its own address and branches (owner-managed).</summary>
public sealed class AgencyCoverageArea : BaseEntity
{
    public const int MaxPerAgency = 40;

    private AgencyCoverageArea() { }

    public Guid AgencyId { get; private set; }
    public int GovernorateId { get; private set; }

    /// <summary>Null covers the whole governorate.</summary>
    public int? DistrictId { get; private set; }

    public static AgencyCoverageArea Create(Guid agencyId, int governorateId, int? districtId, DateTime utcNow)
        => new()
        {
            AgencyId = agencyId,
            GovernorateId = governorateId,
            DistrictId = districtId,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
}
