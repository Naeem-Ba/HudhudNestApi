using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// The one place that turns a request and what its offices reported into a plain-language <see cref="LeadLifecycleState"/>. It is
/// derived on every read and never stored, so the customer, the offices and the administrator always see the same answer and no
/// office can set it. "Response target exceeded" is not a state of its own: it is a flag next to the state
/// (<see cref="PublicLead.ResponseTargetBreachedAt"/>), because a request can be past its target and still be in any open state.
/// </summary>
public static class LeadLifecycle
{
    public static LeadLifecycleState Compute(PublicLead lead, bool anyViewed, bool anyContacted)
        => Compute(lead.ClosedAt, lead.ClosedReason, lead.CustomerOutcome, lead.CustomerConfirmedCompletionAt, lead.GraceEndsAt,
            lead.CustomerConfirmedContactAt, anyViewed, anyContacted);

    public static LeadLifecycleState Compute(
        DateTime? closedAt, LeadClosedReason? closedReason, LeadCustomerOutcome? customerOutcome, DateTime? customerConfirmedCompletionAt,
        DateTime? graceEndsAt, DateTime? customerConfirmedContactAt, bool anyViewed, bool anyContacted)
    {
        if (closedAt is not null)
        {
            return closedReason switch
            {
                LeadClosedReason.Customer when customerConfirmedCompletionAt is not null => LeadLifecycleState.CompletedConfirmedByCustomer,
                LeadClosedReason.Customer => LeadLifecycleState.ClosedByCustomer,
                LeadClosedReason.GraceExpired => LeadLifecycleState.CompletedUnconfirmed,
                _ => LeadLifecycleState.ClosedByAdmin,
            };
        }

        if (graceEndsAt is not null) return LeadLifecycleState.CompletedByOffice;
        if (customerConfirmedContactAt is not null) return LeadLifecycleState.CustomerConfirmedContact;
        if (anyContacted) return LeadLifecycleState.OfficeReportedContact;
        if (anyViewed) return LeadLifecycleState.ViewedNoContact;
        return LeadLifecycleState.NotViewed;
    }

    /// <summary>
    /// The answers a customer may give right now. Nothing once the request is closed or its data was erased. "Still searching" only makes
    /// sense while a completion report waits for them; "not satisfied" only after somebody reported contact or completion.
    /// </summary>
    public static IReadOnlyList<LeadCustomerOutcome> AllowedCustomerActions(PublicLead lead, bool anyContacted, bool anyCompleted)
    {
        if (lead.IsClosed || lead.PersonalDataErasedAt is not null) return [];
        var actions = new List<LeadCustomerOutcome> { LeadCustomerOutcome.AgreedWithOffice, LeadCustomerOutcome.NoLongerNeeded };
        if (lead.GraceEndsAt is not null) actions.Add(LeadCustomerOutcome.StillSearching);
        if (anyContacted || anyCompleted) actions.Add(LeadCustomerOutcome.NotSatisfiedWithContact);
        return actions;
    }

    /// <summary>True for the states that count as a success the customer stood behind (used for fair evaluation of offices).</summary>
    public static bool IsConfirmedSuccess(LeadLifecycleState state) => state == LeadLifecycleState.CompletedConfirmedByCustomer;
}

/// <summary>Transaction-level advisory lock keys for the lead flows. One key per request, so any two changes to the same request take turns.</summary>
public static class LeadLocks
{
    public static long ForLead(Guid leadId) => BitConverter.ToInt64(leadId.ToByteArray(), 0) ^ 0x4C45_4144;
}
