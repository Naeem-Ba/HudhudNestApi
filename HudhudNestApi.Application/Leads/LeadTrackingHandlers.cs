using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// Following one's own request: anonymously with reference number and tracking code, or signed in under "my requests".
/// Whatever is wrong with the reference or the code (unknown, wrong, malformed, no code ever issued, data erased, feature off) gives
/// the same 404 with the same words, so nobody can find out which requests exist. No answer names an office.
/// </summary>
internal static class LeadTrackingView
{
    public const string NotFoundMessage = "لم نجد طلبًا بهذه البيانات. تأكد من الرقم المرجعي ورمز التتبع.";

    public static async Task<PublicLeadTrackingDto> BuildAsync(PublicLead lead, ILeadRepository leads, CancellationToken ct)
    {
        var facts = await leads.GetEscalationFactsAsync(lead.Id, ct);
        var state = LeadLifecycle.Compute(lead, facts.AnyViewed, facts.AnyContacted);
        return new PublicLeadTrackingDto(
            lead.ReferenceCode, lead.Kind, lead.CreatedAt, state, lead.GraceEndsAt, lead.ClosedAt,
            LeadLifecycle.AllowedCustomerActions(lead, facts.AnyContacted, facts.AnyCompleted), lead.CustomerFollowUpNoticeAt != null);
    }

    /// <summary>Finds the request for a reference and code, or throws the one uniform 404.</summary>
    public static async Task<PublicLead> ResolveAsync(string? reference, string? code, ILeadRepository leads, LeadTrackingCodes codes, CancellationToken ct)
    {
        var normalizedReference = (reference ?? string.Empty).Trim().ToUpperInvariant();
        var lead = normalizedReference.Length is > 0 and <= 32 ? await leads.GetByReferenceAsync(normalizedReference, ct) : null;
        // The HMAC is computed even when nothing was found, so the answer does not take longer for a real reference.
        var ok = codes.Verify(normalizedReference, lead?.TrackingCodeHash, lead?.TrackingKeyVersion, code);
        if (!ok || lead is null || lead.PersonalDataErasedAt is not null) throw new NotFoundException(NotFoundMessage);
        return lead;
    }

    public static void RequireAllowed(PublicLead lead, LeadEscalationFacts facts, LeadCustomerOutcome action)
    {
        // A closed request answers a repeat of its own closing answer as "done" (the service decides); everything else is checked here.
        if (lead.IsClosed) return;
        if (!LeadLifecycle.AllowedCustomerActions(lead, facts.AnyContacted, facts.AnyCompleted).Contains(action))
            throw new ConflictException("هذا الإجراء غير متاح لطلبك الآن.", "LEAD_ACTION_NOT_AVAILABLE");
    }
}

// ── Anonymous: reference + tracking code ─────────────────────────────────────

public sealed record TrackPublicLeadQuery(string? ReferenceCode, string? TrackingCode) : IRequest<PublicLeadTrackingDto>;

public sealed class TrackPublicLeadQueryValidator : AbstractValidator<TrackPublicLeadQuery>
{
    public TrackPublicLeadQueryValidator()
    {
        RuleFor(x => x.ReferenceCode).NotEmpty().MaximumLength(32);
        RuleFor(x => x.TrackingCode).NotEmpty().MaximumLength(64);
    }
}

public sealed class TrackPublicLeadQueryHandler : IRequestHandler<TrackPublicLeadQuery, PublicLeadTrackingDto>
{
    private readonly ILeadRepository _leads;
    private readonly LeadTrackingCodes _codes;

    public TrackPublicLeadQueryHandler(ILeadRepository leads, LeadTrackingCodes codes) { _leads = leads; _codes = codes; }

    public async Task<PublicLeadTrackingDto> Handle(TrackPublicLeadQuery request, CancellationToken ct)
    {
        var lead = await LeadTrackingView.ResolveAsync(request.ReferenceCode, request.TrackingCode, _leads, _codes, ct);
        return await LeadTrackingView.BuildAsync(lead, _leads, ct);
    }
}

public sealed record TrackPublicLeadActionCommand(string? ReferenceCode, string? TrackingCode, LeadCustomerOutcome Action, string? Note)
    : IRequest<PublicLeadTrackingDto>;

public sealed class TrackPublicLeadActionCommandValidator : AbstractValidator<TrackPublicLeadActionCommand>
{
    public TrackPublicLeadActionCommandValidator()
    {
        RuleFor(x => x.ReferenceCode).NotEmpty().MaximumLength(32);
        RuleFor(x => x.TrackingCode).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Action).IsInEnum().WithMessage("الخيار غير صالح.").WithErrorCode("LEAD_OUTCOME_INVALID");
        RuleFor(x => x.Note).Must(n => n is null || n.Length <= 1000).WithMessage("الملاحظة طويلة جدًا.").WithErrorCode("NOTE_TOO_LONG");
    }
}

public sealed class TrackPublicLeadActionCommandHandler : IRequestHandler<TrackPublicLeadActionCommand, PublicLeadTrackingDto>
{
    private readonly ILeadRepository _leads;
    private readonly LeadTrackingCodes _codes;
    private readonly LeadLifecycleService _lifecycle;

    public TrackPublicLeadActionCommandHandler(ILeadRepository leads, LeadTrackingCodes codes, LeadLifecycleService lifecycle)
    { _leads = leads; _codes = codes; _lifecycle = lifecycle; }

    public async Task<PublicLeadTrackingDto> Handle(TrackPublicLeadActionCommand request, CancellationToken ct)
    {
        var lead = await LeadTrackingView.ResolveAsync(request.ReferenceCode, request.TrackingCode, _leads, _codes, ct);
        var facts = await _leads.GetEscalationFactsAsync(lead.Id, ct);
        LeadTrackingView.RequireAllowed(lead, facts, request.Action);
        await _lifecycle.ApplyCustomerActionAsync(lead.Id, request.Action, request.Note, ct);
        var fresh = await _leads.FindLeadAsync(lead.Id, ct) ?? throw new NotFoundException(LeadTrackingView.NotFoundMessage);
        return await LeadTrackingView.BuildAsync(fresh, _leads, ct);
    }
}

// ── Signed in: my requests ───────────────────────────────────────────────────

public sealed record GetMyPublicLeadsQuery(Guid UserId, int Page, int PageSize) : IRequest<PagedResult<MyPublicLeadDto>>;

public sealed class GetMyPublicLeadsQueryHandler : IRequestHandler<GetMyPublicLeadsQuery, PagedResult<MyPublicLeadDto>>
{
    private readonly ILeadReader _reader;
    public GetMyPublicLeadsQueryHandler(ILeadReader reader) => _reader = reader;

    public Task<PagedResult<MyPublicLeadDto>> Handle(GetMyPublicLeadsQuery request, CancellationToken ct)
        => _reader.MyLeadsAsync(request.UserId, Math.Max(1, request.Page), Math.Clamp(request.PageSize, 1, 50), ct);
}

public sealed record ApplyMyPublicLeadActionCommand(Guid UserId, Guid LeadId, LeadCustomerOutcome Action, string? Note) : IRequest<MyPublicLeadDto>;

public sealed class ApplyMyPublicLeadActionCommandValidator : AbstractValidator<ApplyMyPublicLeadActionCommand>
{
    public ApplyMyPublicLeadActionCommandValidator()
    {
        RuleFor(x => x.Action).IsInEnum().WithMessage("الخيار غير صالح.").WithErrorCode("LEAD_OUTCOME_INVALID");
        RuleFor(x => x.Note).Must(n => n is null || n.Length <= 1000).WithMessage("الملاحظة طويلة جدًا.").WithErrorCode("NOTE_TOO_LONG");
    }
}

public sealed class ApplyMyPublicLeadActionCommandHandler : IRequestHandler<ApplyMyPublicLeadActionCommand, MyPublicLeadDto>
{
    private const string NotFoundMessage = "الطلب غير موجود.";
    private readonly ILeadRepository _leads;
    private readonly LeadLifecycleService _lifecycle;

    public ApplyMyPublicLeadActionCommandHandler(ILeadRepository leads, LeadLifecycleService lifecycle) { _leads = leads; _lifecycle = lifecycle; }

    public async Task<MyPublicLeadDto> Handle(ApplyMyPublicLeadActionCommand request, CancellationToken ct)
    {
        // Ownership is decided by the user id from the token, and a request of somebody else looks exactly like one that does not exist.
        var lead = await _leads.FindLeadAsync(request.LeadId, ct);
        if (lead is null || lead.UserId != request.UserId) throw new NotFoundException(NotFoundMessage);

        var facts = await _leads.GetEscalationFactsAsync(lead.Id, ct);
        LeadTrackingView.RequireAllowed(lead, facts, request.Action);
        await _lifecycle.ApplyCustomerActionAsync(lead.Id, request.Action, request.Note, ct);

        var fresh = await _leads.FindLeadAsync(lead.Id, ct) ?? throw new NotFoundException(NotFoundMessage);
        var view = await LeadTrackingView.BuildAsync(fresh, _leads, ct);
        return new MyPublicLeadDto(
            fresh.Id, view.ReferenceCode, view.Kind, view.CreatedAt, view.State, view.GraceEndsAt, view.ClosedAt, view.AllowedActions, view.StillFollowing);
    }
}
