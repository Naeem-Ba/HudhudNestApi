using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Newsletter;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Newsletter;
using HudhudNestApi.Domain.Newsletter.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace HudhudNestApi.Application.Tests.Newsletter;

/// <summary>
/// Lifecycle through the service with an in-memory repository: refuse-then-opt-in, confirm, withdraw, no duplicates,
/// and that only a confirmed address is ever reported as able to receive marketing.
/// </summary>
public sealed class NewsletterSubscriptionServiceTests
{
    private readonly InMemoryRepo _repo = new();
    private readonly CapturingMailer _mailer = new();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Clock _clock = new(new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc));

    private NewsletterSubscriptionService Sut() => new(_repo, _mailer, _uow.Object, _clock, NullLogger<NewsletterSubscriptionService>.Instance);

    private static NewsletterRequest Req(string email = "a@example.com", Guid? userId = null)
        => new(email, userId, "ar", "2026-11-13", ConsentSource.Web, ConsentMethod.UncheckedCheckbox);

    [Fact]
    public async Task Request_CreatesOnePendingRow_AndSendsTheConfirmation()
    {
        var outcome = await Sut().RequestAsync(Req());

        Assert.Equal(NewsletterRequestOutcome.ConfirmationSent, outcome);
        var row = Assert.Single(_repo.Rows);
        Assert.Equal(NewsletterSubscriptionStatus.Pending, row.Status);
        Assert.Single(_mailer.Sent);
        Assert.False(row.CanReceiveMarketing);
    }

    [Fact]
    public async Task RepeatedRequests_ForTheSameAddress_NeverDuplicate()
    {
        var sut = Sut();
        await sut.RequestAsync(Req("A@Example.com"));
        await sut.RequestAsync(Req("a@example.com "));

        Assert.Single(_repo.Rows);
        Assert.Equal(2, _mailer.Sent.Count);
    }

    [Fact]
    public async Task Confirm_ThenUnsubscribe_ByToken_FullLifecycle()
    {
        var sut = Sut();
        await sut.RequestAsync(Req());
        var (token, unsubscribe) = _mailer.Sent.Single();

        Assert.Equal(NewsletterConfirmOutcome.Confirmed, await sut.ConfirmAsync(token, ConsentSource.Web));
        Assert.Equal(NewsletterConfirmOutcome.InvalidOrExpired, await sut.ConfirmAsync(token, ConsentSource.Web));
        Assert.True(_repo.Rows.Single().CanReceiveMarketing);

        // Already active: a new request sends nothing.
        Assert.Equal(NewsletterRequestOutcome.AlreadyActive, await sut.RequestAsync(Req()));
        Assert.Single(_mailer.Sent);

        Assert.Equal(NewsletterUnsubscribeOutcome.Unsubscribed, await sut.UnsubscribeByTokenAsync(unsubscribe, ConsentSource.Web));
        Assert.Equal(NewsletterUnsubscribeOutcome.AlreadyUnsubscribed, await sut.UnsubscribeByTokenAsync(unsubscribe, ConsentSource.Web));
        Assert.False(_repo.Rows.Single().CanReceiveMarketing);
        Assert.Equal(NewsletterUnsubscribeOutcome.InvalidToken, await sut.UnsubscribeByTokenAsync("nope", ConsentSource.Web));
    }

    [Fact]
    public async Task ExpiredConfirmation_IsRefused()
    {
        var sut = Sut();
        await sut.RequestAsync(Req());
        _clock.Now = _clock.Now.Add(NewsletterSubscription.ConfirmationLifetime).AddMinutes(1);

        Assert.Equal(NewsletterConfirmOutcome.InvalidOrExpired, await sut.ConfirmAsync(_mailer.Sent.Single().Token, ConsentSource.Web));
        Assert.False(_repo.Rows.Single().CanReceiveMarketing);
    }

    [Fact]
    public async Task UnsubscribeUser_WithdrawsEveryLinkedSubscription_AndStatusShowsIt()
    {
        var userId = Guid.NewGuid();
        var sut = Sut();
        await sut.RequestAsync(Req(userId: userId));
        await sut.ConfirmAsync(_mailer.Sent.Single().Token, ConsentSource.Web);

        Assert.Equal("Active", (await sut.GetForUserAsync(userId)).Status);
        Assert.Equal(1, await sut.UnsubscribeUserAsync(userId, ConsentSource.Web, ConsentMethod.AccountSettings));
        Assert.Equal(0, await sut.UnsubscribeUserAsync(userId, ConsentSource.Web, ConsentMethod.AccountSettings));
        Assert.Equal("Unsubscribed", (await sut.GetForUserAsync(userId)).Status);
        Assert.Equal("None", (await sut.GetForUserAsync(Guid.NewGuid())).Status);
    }

    [Fact]
    public async Task MailerFailure_KeepsThePendingRow_AndReportsIt()
    {
        _mailer.Fail = true;
        Assert.Equal(NewsletterRequestOutcome.ConfirmationNotSent, await Sut().RequestAsync(Req()));
        Assert.Equal(NewsletterSubscriptionStatus.Pending, _repo.Rows.Single().Status);
    }

    [Fact]
    public void Validator_RequiresExplicitConsent()
    {
        var validator = new RequestNewsletterSubscriptionCommandValidator();
        var refused = validator.Validate(new RequestNewsletterSubscriptionCommand("a@example.com", null, "ar", "v", false, ConsentSource.Web, ConsentMethod.UncheckedCheckbox));
        Assert.Contains(refused.Errors, e => e.ErrorCode == RequestNewsletterSubscriptionCommandValidator.ConsentRequiredCode);
        Assert.True(validator.Validate(new RequestNewsletterSubscriptionCommand("a@example.com", null, "ar", "v", true, ConsentSource.Web, ConsentMethod.UncheckedCheckbox)).IsValid);
    }

    private sealed class InMemoryRepo : INewsletterSubscriptionRepository
    {
        public List<NewsletterSubscription> Rows { get; } = new();

        public void Add(NewsletterSubscription subscription) => Rows.Add(subscription);

        public Task<NewsletterSubscription?> GetByEmailHashAsync(string emailHash, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(r => r.EmailHash == emailHash));

        public Task<NewsletterSubscription?> GetByConfirmationTokenHashAsync(string tokenHash, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(r => r.ConfirmationTokenHash == tokenHash));

        public Task<NewsletterSubscription?> GetByUnsubscribeTokenAsync(string token, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(r => r.UnsubscribeToken == token));

        public Task<IReadOnlyList<NewsletterSubscription>> GetByUserIdAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<NewsletterSubscription>>(Rows.Where(r => r.UserId == userId).ToList());
    }

    private sealed class CapturingMailer : INewsletterMailer
    {
        public List<(string Token, string Unsubscribe)> Sent { get; } = new();

        public bool Fail { get; set; }

        public Task<bool> SendConfirmationAsync(string email, string language, string confirmationToken, string unsubscribeToken, CancellationToken ct = default)
        {
            if (Fail)
                return Task.FromResult(false);
            Sent.Add((confirmationToken, unsubscribeToken));
            return Task.FromResult(true);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public Clock(DateTime now) => Now = now;

        public DateTime Now { get; set; }

        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }
}
