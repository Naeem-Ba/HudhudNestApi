using FluentValidation;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Newsletter.Entities;
using MediatR;

namespace HudhudNestApi.Application.Newsletter;

/// <summary>
/// Public or signed-in request to receive the newsletter. <see cref="ConsentGiven"/> must be true: it is the separate,
/// unchecked box on the form. The answer never reveals whether the address was already known (no enumeration).
/// </summary>
public sealed record RequestNewsletterSubscriptionCommand(
    string Email,
    Guid? UserId,
    string? Language,
    string PolicyVersion,
    bool ConsentGiven,
    ConsentSource Source,
    ConsentMethod Method) : IRequest<NewsletterRequestOutcome>;

public sealed class RequestNewsletterSubscriptionCommandValidator : AbstractValidator<RequestNewsletterSubscriptionCommand>
{
    public const string ConsentRequiredCode = "NEWSLETTER_CONSENT_REQUIRED";

    public RequestNewsletterSubscriptionCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .MaximumLength(NewsletterSubscription.MaxEmailLength)
            .EmailAddress();
        RuleFor(x => x.ConsentGiven)
            .Equal(true)
            .WithErrorCode(ConsentRequiredCode)
            .WithMessage("Marketing consent must be given explicitly.");
        RuleFor(x => x.PolicyVersion).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Language).MaximumLength(16);
        RuleFor(x => x.Source).IsInEnum();
        RuleFor(x => x.Method).IsInEnum();
    }
}

public sealed class RequestNewsletterSubscriptionCommandHandler
    : IRequestHandler<RequestNewsletterSubscriptionCommand, NewsletterRequestOutcome>
{
    private readonly INewsletterSubscriptionService _service;

    public RequestNewsletterSubscriptionCommandHandler(INewsletterSubscriptionService service) => _service = service;

    public Task<NewsletterRequestOutcome> Handle(RequestNewsletterSubscriptionCommand request, CancellationToken ct)
        => _service.RequestAsync(
            new NewsletterRequest(request.Email, request.UserId, request.Language, request.PolicyVersion, request.Source, request.Method),
            ct);
}

public sealed record ConfirmNewsletterSubscriptionCommand(string Token, ConsentSource Source) : IRequest<NewsletterConfirmOutcome>;

public sealed class ConfirmNewsletterSubscriptionCommandHandler
    : IRequestHandler<ConfirmNewsletterSubscriptionCommand, NewsletterConfirmOutcome>
{
    private readonly INewsletterSubscriptionService _service;

    public ConfirmNewsletterSubscriptionCommandHandler(INewsletterSubscriptionService service) => _service = service;

    public Task<NewsletterConfirmOutcome> Handle(ConfirmNewsletterSubscriptionCommand request, CancellationToken ct)
        => _service.ConfirmAsync(request.Token, request.Source, ct);
}

public sealed record UnsubscribeNewsletterCommand(string Token, ConsentSource Source) : IRequest<NewsletterUnsubscribeOutcome>;

public sealed class UnsubscribeNewsletterCommandHandler
    : IRequestHandler<UnsubscribeNewsletterCommand, NewsletterUnsubscribeOutcome>
{
    private readonly INewsletterSubscriptionService _service;

    public UnsubscribeNewsletterCommandHandler(INewsletterSubscriptionService service) => _service = service;

    public Task<NewsletterUnsubscribeOutcome> Handle(UnsubscribeNewsletterCommand request, CancellationToken ct)
        => _service.UnsubscribeByTokenAsync(request.Token, request.Source, ct);
}

public sealed record UnsubscribeMyNewsletterCommand(Guid UserId, ConsentSource Source) : IRequest<int>;

public sealed class UnsubscribeMyNewsletterCommandHandler : IRequestHandler<UnsubscribeMyNewsletterCommand, int>
{
    private readonly INewsletterSubscriptionService _service;

    public UnsubscribeMyNewsletterCommandHandler(INewsletterSubscriptionService service) => _service = service;

    public Task<int> Handle(UnsubscribeMyNewsletterCommand request, CancellationToken ct)
        => _service.UnsubscribeUserAsync(request.UserId, request.Source, ConsentMethod.AccountSettings, ct);
}

public sealed record GetMyNewsletterStatusQuery(Guid UserId) : IRequest<NewsletterStatusDto>;

public sealed class GetMyNewsletterStatusQueryHandler : IRequestHandler<GetMyNewsletterStatusQuery, NewsletterStatusDto>
{
    private readonly INewsletterSubscriptionService _service;

    public GetMyNewsletterStatusQueryHandler(INewsletterSubscriptionService service) => _service = service;

    public Task<NewsletterStatusDto> Handle(GetMyNewsletterStatusQuery request, CancellationToken ct)
        => _service.GetForUserAsync(request.UserId, ct);
}
