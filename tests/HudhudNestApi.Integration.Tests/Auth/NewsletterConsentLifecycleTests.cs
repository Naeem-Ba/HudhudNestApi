using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Application.Newsletter;
using HudhudNestApi.Application.Users.Commands.DeleteUser;
using HudhudNestApi.Domain.Compliance.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Newsletter;
using HudhudNestApi.Infrastructure.Compliance;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Users;
using Xunit;
using IdentityEmailSender = Microsoft.AspNetCore.Identity.UI.Services.IEmailSender;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Legal review 2026-11-13, end to end on real Postgres and the real HTTP pipeline: register without marketing consent,
/// opt in later with a separate consent, double opt-in, a marketing send, unsubscribe without sign-in, the send being
/// refused afterwards while service mail still goes out, account deletion keeping only the withdrawal evidence, legal
/// hold blocking scheduled erasure, and the retention sweep.
/// </summary>
[Collection("AuthPostgres")]
public sealed class NewsletterConsentLifecycleTests
{
    private const string Password = "MyStrong!Pass93x";
    private const string FrontendOrigin = "https://hudhudnest.com";

    private sealed class MailSink : IApplicationEmailSender, IdentityEmailSender
    {
        public ConcurrentQueue<EmailMessage> Sent { get; } = new();

        public Task SendEmailAsync(string email, string subject, string htmlMessage)
            => SendEmailAsync(new EmailMessage(email, subject, htmlMessage), CancellationToken.None);

        public Task SendEmailAsync(EmailMessage message, CancellationToken ct = default)
        {
            Sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    private static (WebApplicationFactory<Program> Factory, HttpClient Client, MailSink Mail) Start(PostgresAuthTestFactory database)
    {
        var mail = new MailSink();
        var factory = database.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Frontend:BaseUrl"] = FrontendOrigin,
                    ["Newsletter:OneClickUnsubscribeBaseUrl"] = "https://api.hudhudnest.com"
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IApplicationEmailSender>();
                services.RemoveAll<IdentityEmailSender>();
                services.AddSingleton<IApplicationEmailSender>(mail);
                services.AddSingleton<IdentityEmailSender>(mail);
            });
        });
        return (factory, factory.CreateClient(), mail);
    }

    private static object RegisterBody(string email, bool newsletterOptIn) => new
    {
        firstName = "Test",
        lastName = "Person",
        email,
        password = Password,
        privacyPolicyAccepted = true,
        privacyPolicyVersion = "2026-11-13",
        termsAccepted = true,
        termsVersion = "2026-11-13",
        consentSource = "Web",
        language = "de",
        newsletterOptIn
    };

    private static string Token(EmailMessage message, string path)
    {
        var link = Regex.Match(message.Text!, $@"https?://\S*{Regex.Escape(path)}\?token=\S+").Value;
        Assert.False(string.IsNullOrEmpty(link), $"No {path} link in the mail.");
        return Uri.UnescapeDataString(link[(link.IndexOf("token=", StringComparison.Ordinal) + 6)..]);
    }

    [Fact]
    public async Task Register_Refuse_OptInLater_Confirm_Send_Unsubscribe_Refused_ServiceMailStillFlows()
    {
        await using var database = new PostgresAuthTestFactory();
        await database.PrepareDatabaseAsync();
        var (factory, client, mail) = Start(database);
        await using var host = factory;
        var email = $"nl-{Guid.NewGuid():N}@example.com";

        // 1-3. Register, accept Terms and Privacy, refuse marketing.
        var register = await client.PostAsJsonAsync("/api/auth/register", RegisterBody(email, newsletterOptIn: false));
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var userId = Guid.Parse((await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetString()!);
        Assert.Single(mail.Sent); // only the address confirmation
        mail.Sent.Clear();

        await database.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var consents = await db.ConsentRecords.AsNoTracking().Where(c => c.UserId == userId).ToListAsync();
            Assert.Equal(2, consents.Count);
            Assert.All(consents, c =>
            {
                Assert.Equal("de", c.Language);
                Assert.Equal(ConsentMethod.UncheckedCheckbox, c.Method);
                Assert.Equal("2026-11-13", c.PolicyVersion);
            });
            Assert.False(await db.NewsletterSubscriptions.AnyAsync(s => s.UserId == userId));
        });

        // Without the separate consent the request is refused.
        var noConsent = await client.PostAsJsonAsync("/api/newsletter/subscriptions", new { email, consent = false, policyVersion = "2026-11-13", language = "de" });
        Assert.NotEqual(HttpStatusCode.Accepted, noConsent.StatusCode);
        Assert.Empty(mail.Sent);

        // 4-5. Opt in later with an independent consent: a confirmation mail, nothing marketing yet.
        var subscribe = await client.PostAsJsonAsync("/api/newsletter/subscriptions", new { email, consent = true, policyVersion = "2026-11-13", language = "de" });
        Assert.Equal(HttpStatusCode.Accepted, subscribe.StatusCode);
        var confirmation = Assert.Single(mail.Sent);
        mail.Sent.Clear();
        Assert.Equal(email, confirmation.To);
        var confirmToken = Token(confirmation, "/newsletter/confirm");
        var unsubscribeToken = Token(confirmation, "/newsletter/unsubscribe");

        await InScopeAsync(factory, async services =>
        {
            var marketing = services.GetRequiredService<IMarketingEmailSender>();
            Assert.False(await marketing.SendAsync(email, "Offer", "<p>Hi</p>", "Hi"));
        });
        Assert.Empty(mail.Sent);

        var confirm = await client.PostAsJsonAsync("/api/newsletter/confirm", new { token = confirmToken });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var replay = await client.PostAsJsonAsync("/api/newsletter/confirm", new { token = confirmToken });
        Assert.NotEqual(HttpStatusCode.InternalServerError, replay.StatusCode);

        // A campaign to a confirmed address goes out with the unsubscribe link and one-click headers.
        await InScopeAsync(factory, async services =>
        {
            var marketing = services.GetRequiredService<IMarketingEmailSender>();
            Assert.True(await marketing.SendAsync(email, "Offer", "<p>Hi</p>", "Hi"));
        });
        var campaign = Assert.Single(mail.Sent);
        mail.Sent.Clear();
        Assert.NotNull(campaign.Headers);
        Assert.Contains("one-click", campaign.Headers!["List-Unsubscribe"]);
        Assert.Equal("List-Unsubscribe=One-Click", campaign.Headers["List-Unsubscribe-Post"]);
        Assert.Contains("/newsletter/unsubscribe?token=", campaign.Text);

        // 6. Unsubscribe without signing in.
        var unsubscribe = await client.PostAsJsonAsync("/api/newsletter/unsubscribe", new { token = unsubscribeToken });
        Assert.Equal(HttpStatusCode.OK, unsubscribe.StatusCode);
        var badToken = await client.PostAsJsonAsync("/api/newsletter/unsubscribe", new { token = "not-a-real-token" });
        Assert.Equal(HttpStatusCode.BadRequest, badToken.StatusCode);

        // 7-8. A later campaign is refused.
        await InScopeAsync(factory, async services =>
        {
            var marketing = services.GetRequiredService<IMarketingEmailSender>();
            Assert.False(await marketing.SendAsync(email, "Offer 2", "<p>Hi</p>", "Hi"));
        });
        Assert.Empty(mail.Sent);

        // 9. Service mail is not affected by the withdrawal.
        var reset = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email, language = "de" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Contains(mail.Sent, m => m.To == email);

        // Evidence trail: requested, confirmed, withdrawn; one row only.
        await database.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var row = await db.NewsletterSubscriptions.Include(s => s.Events).AsNoTracking().SingleAsync(s => s.EmailHash == HudhudNestApi.Domain.Newsletter.Entities.NewsletterSubscription.HashEmail(email));
            Assert.Equal(NewsletterSubscriptionStatus.Unsubscribed, row.Status);
            Assert.Equal(
                new[] { NewsletterConsentEventType.Requested, NewsletterConsentEventType.Confirmed, NewsletterConsentEventType.Withdrawn },
                row.Events.OrderBy(e => e.OccurredAtUtc).Select(e => e.Type).ToArray());
        });
    }

    [Fact]
    public async Task AccountDeletion_WithdrawsAndErasesTheAddress_KeepsEvidence_AndLegalHoldBlocksTheSweep()
    {
        await using var database = new PostgresAuthTestFactory();
        await database.PrepareDatabaseAsync();
        var (factory, client, mail) = Start(database);
        await using var host = factory;
        var email = $"nl-del-{Guid.NewGuid():N}@example.com";

        var register = await client.PostAsJsonAsync("/api/auth/register", RegisterBody(email, newsletterOptIn: true));
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var userId = Guid.Parse((await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetString()!);
        var confirmation = mail.Sent.Single(m => m.Text!.Contains("/newsletter/confirm"));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/newsletter/confirm", new { token = Token(confirmation, "/newsletter/confirm") })).StatusCode);

        // Schedule the deletion, then place a legal hold: the sweep must not execute it.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var account = await db.UserAccounts.SingleAsync(a => a.Id == userId);
            account.RequestDeletion(TimeSpan.FromDays(30), DateTime.UtcNow.AddDays(-31));
            db.LegalHolds.Add(LegalHold.Place(userId, "Integration test dispute", userId, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        Assert.Equal(0, await SweepAsync(factory));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False((await db.UserAccounts.AsNoTracking().SingleAsync(a => a.Id == userId)).IsDeleted);
            var hold = await db.LegalHolds.SingleAsync(h => h.UserAccountId == userId);
            hold.Release(userId, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await SweepAsync(factory));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True((await db.UserAccounts.AsNoTracking().SingleAsync(a => a.Id == userId)).IsDeleted);
            var row = await db.NewsletterSubscriptions.Include(s => s.Events).AsNoTracking()
                .SingleAsync(s => s.EmailHash == HudhudNestApi.Domain.Newsletter.Entities.NewsletterSubscription.HashEmail(email));
            Assert.Equal(NewsletterSubscriptionStatus.Unsubscribed, row.Status);
            Assert.Null(row.Email);
            Assert.Null(row.UserId);
            Assert.Contains(row.Events, e => e.Type == NewsletterConsentEventType.Withdrawn && e.Method == ConsentMethod.AccountDeletion);
            // The proof of the Terms/Privacy acceptance is kept after the erasure.
            Assert.Equal(2, await db.ConsentRecords.CountAsync(c => c.UserId == userId));
        }

        // The erased address stays suppressed.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<IMarketingEmailSender>().SendAsync(email, "Offer", "<p/>", "x"));
        }
    }

    [Fact]
    public async Task RetentionSweep_ErasesOldWithdrawals_AndDeletesStaleUnconfirmedRequests()
    {
        await using var database = new PostgresAuthTestFactory();
        await database.PrepareDatabaseAsync();
        var (factory, client, mail) = Start(database);
        await using var host = factory;
        var withdrawn = $"nl-old-{Guid.NewGuid():N}@example.com";
        var unconfirmed = $"nl-pending-{Guid.NewGuid():N}@example.com";

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/newsletter/subscriptions", new { email = withdrawn, consent = true, policyVersion = "2026-11-13" })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/newsletter/subscriptions", new { email = unconfirmed, consent = true, policyVersion = "2026-11-13" })).StatusCode);
        var first = mail.Sent.Single(m => m.To == withdrawn);
        await client.PostAsJsonAsync("/api/newsletter/confirm", new { token = Token(first, "/newsletter/confirm") });
        await client.PostAsJsonAsync("/api/newsletter/unsubscribe", new { token = Token(first, "/newsletter/unsubscribe") });

        await using var scope = factory.Services.CreateAsyncScope();
        var sweep = new ComplianceRetentionHostedService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<ILogger<ComplianceRetentionHostedService>>());

        var now = DateTime.UtcNow;
        var early = await sweep.RunOnceAsync(CancellationToken.None, now);
        Assert.Equal(0, early.ErasedNewsletterEmails);
        Assert.Equal(0, early.UnconfirmedNewsletter);

        var later = await sweep.RunOnceAsync(CancellationToken.None, now.AddDays(1096));
        Assert.Equal(1, later.ErasedNewsletterEmails);
        Assert.Equal(1, later.UnconfirmedNewsletter);

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var erased = await db.NewsletterSubscriptions.AsNoTracking()
            .SingleAsync(s => s.EmailHash == HudhudNestApi.Domain.Newsletter.Entities.NewsletterSubscription.HashEmail(withdrawn));
        Assert.Null(erased.Email);
        Assert.False(await db.NewsletterSubscriptions.AnyAsync(s => s.EmailHash == HudhudNestApi.Domain.Newsletter.Entities.NewsletterSubscription.HashEmail(unconfirmed)));
    }

    // The test host's own container (with the mail sink), not the base factory's.
    private static async Task InScopeAsync(WebApplicationFactory<Program> factory, Func<IServiceProvider, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider);
    }

    private static async Task<int> SweepAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var sweep = new AccountDeletionSweepHostedService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<IHostEnvironment>(),
            scope.ServiceProvider.GetRequiredService<ILogger<AccountDeletionSweepHostedService>>());
        return await sweep.SweepAsync(CancellationToken.None);
    }
}
