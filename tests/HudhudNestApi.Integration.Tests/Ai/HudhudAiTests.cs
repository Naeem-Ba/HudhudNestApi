using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Ai;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Ai;

/// <summary>
/// Hudhud AI Stage 0 over real HTTP, real tokens and real Postgres: guests (nothing stored, daily allowance),
/// signed-in conversations (stored, owner-only), idempotent retries, feedback, delete, comparison and the data export.
/// </summary>
public sealed class HudhudAiTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new(new Dictionary<string, string?>
    {
        ["HudhudAi:Enabled"] = "true",
        ["HudhudAi:GuestMessagesPerDay"] = "2",
        ["HudhudAi:UserMessagesPerDay"] = "6",
        ["HudhudAi:GuestHashKey"] = "integration-test-guest-key",
    });

    public async Task InitializeAsync() => await _factory.PrepareDatabaseAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string text, Guid? conversationId = null, Guid? clientMessageId = null, object? compareIds = null)
        => client.PostAsJsonAsync(conversationId is null ? "/api/ai/messages" : $"/api/ai/conversations/{conversationId}/messages",
            new { text, language = "ar", clientMessageId, compareIds });

    private Task<int> CountAsync(Func<AppDbContext, Task<int>> query)
        => _factory.InScopeAsync(services => query(services.GetRequiredService<AppDbContext>()));

    [Fact(DisplayName = "Guest: answers with public listings, stores nothing, and stops at the daily allowance")]
    public async Task GuestFlow()
    {
        var owner = await _factory.SeedUserAsync("owner");
        var propertyId = await _factory.SeedPropertyAsync(owner.Id);
        var guest = _factory.CreateClient();

        var status = await ReadJson(await guest.GetAsync("/api/ai/status"), HttpStatusCode.OK);
        Assert.True(status.GetProperty("enabled").GetBoolean());
        Assert.False(status.GetProperty("modelAvailable").GetBoolean());

        var answer = await ReadJson(await Send(guest, "بدي عقار للبيع"), HttpStatusCode.OK);
        Assert.Equal("results", answer.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("conversationId").ValueKind);
        Assert.Equal("ForSale", answer.GetProperty("understoodFilter").GetProperty("listingType").GetString());
        var cards = answer.GetProperty("results").GetProperty("cards");
        Assert.Contains(cards.EnumerateArray(), c => c.GetProperty("id").GetGuid() == propertyId);
        Assert.StartsWith("/properties?listingType=ForSale", answer.GetProperty("results").GetProperty("searchUrl").GetString());
        Assert.Equal(1, answer.GetProperty("usage").GetProperty("remainingToday").GetInt32());

        Assert.Equal(0, await CountAsync(db => db.AiConversations.CountAsync()));
        Assert.Equal(0, await CountAsync(db => db.AiMessages.CountAsync()));
        // Only a keyed hash identifies the guest.
        var keys = await _factory.InScopeAsync(async s => await s.GetRequiredService<AppDbContext>().AiUsageDays.Select(u => u.SubjectKey).ToListAsync());
        Assert.All(keys, k => Assert.Matches("^g:[0-9a-f]{40}$", k));

        await ReadJson(await Send(guest, "مرحبا"), HttpStatusCode.OK);
        var refused = await guest.PostAsJsonAsync("/api/ai/messages", new { text = "شقة", language = "ar" });
        var body = await ReadJson(refused, HttpStatusCode.TooManyRequests);
        Assert.Equal("AI_QUOTA_DAILY", body.GetProperty("code").GetString());
        Assert.True(refused.Headers.RetryAfter is not null);

        // Guests have no stored conversations to continue.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(guest, "شقة", Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/ai/conversations")).StatusCode);
    }

    [Fact(DisplayName = "User: conversation is stored, continued, reloaded and deleted; other users get 404")]
    public async Task UserConversationLifecycle()
    {
        var owner = await _factory.SeedUserAsync("owner");
        var propertyId = await _factory.SeedPropertyAsync(owner.Id);
        var user = await _factory.SeedUserAsync("asker");
        var other = await _factory.SeedUserAsync("other");
        var client = _factory.AuthedClient(user.AccessToken);
        var otherClient = _factory.AuthedClient(other.AccessToken);

        var first = await ReadJson(await Send(client, "عقار للبيع", clientMessageId: Guid.NewGuid()), HttpStatusCode.OK);
        var conversationId = first.GetProperty("conversationId").GetGuid();
        Assert.Equal("results", first.GetProperty("kind").GetString());

        // A follow-up refines the stored filter.
        var clientId = Guid.NewGuid();
        var second = await ReadJson(await Send(client, "ومو أرضي", conversationId, clientId), HttpStatusCode.OK);
        Assert.Equal("ForSale", second.GetProperty("understoodFilter").GetProperty("listingType").GetString());
        Assert.Equal(1, second.GetProperty("understoodFilter").GetProperty("floorFrom").GetInt32());
        var remaining = second.GetProperty("usage").GetProperty("remainingToday").GetInt32();

        // A retried request is answered once and not counted again.
        var retry = await ReadJson(await Send(client, "ومو أرضي", conversationId, clientId), HttpStatusCode.OK);
        Assert.Equal(second.GetProperty("messageId").GetGuid(), retry.GetProperty("messageId").GetGuid());
        var usage = await ReadJson(await client.GetAsync("/api/ai/usage"), HttpStatusCode.OK);
        Assert.Equal(remaining, usage.GetProperty("remainingToday").GetInt32());
        Assert.Equal(4, await CountAsync(db => db.AiMessages.CountAsync()));

        var list = await ReadJson(await client.GetAsync("/api/ai/conversations"), HttpStatusCode.OK);
        Assert.Equal(conversationId, list[0].GetProperty("id").GetGuid());
        Assert.Equal(4, list[0].GetProperty("messageCount").GetInt32());

        var detail = await ReadJson(await client.GetAsync($"/api/ai/conversations/{conversationId}"), HttpStatusCode.OK);
        var messages = detail.GetProperty("messages");
        Assert.Equal(["user", "assistant", "user", "assistant"], messages.EnumerateArray().Select(m => m.GetProperty("role").GetString()));
        Assert.Contains(messages[1].GetProperty("cards").EnumerateArray(), c => c.GetProperty("id").GetGuid() == propertyId);

        // Cards are reloaded from public listings only: an unpublished listing disappears from history.
        await _factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var p = await db.Properties.SingleAsync(x => x.Id == propertyId);
            p.Unpublish();
            await db.SaveChangesAsync();
        });
        detail = await ReadJson(await client.GetAsync($"/api/ai/conversations/{conversationId}"), HttpStatusCode.OK);
        Assert.Empty(detail.GetProperty("messages")[1].GetProperty("cards").EnumerateArray());

        // Ownership: every route answers 404 to another user.
        var assistantId = messages[1].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.GetAsync($"/api/ai/conversations/{conversationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(otherClient, "شقة", conversationId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.PostAsJsonAsync($"/api/ai/messages/{assistantId}/feedback", new { rating = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.DeleteAsync($"/api/ai/conversations/{conversationId}")).StatusCode);
        Assert.Empty((await ReadJson(await otherClient.GetAsync("/api/ai/conversations"), HttpStatusCode.OK)).EnumerateArray());

        // Feedback: only ±1 on an assistant answer.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"/api/ai/messages/{assistantId}/feedback", new { rating = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync($"/api/ai/messages/{assistantId}/feedback", new { rating = 5 })).StatusCode);
        var userMessageId = messages[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"/api/ai/messages/{userMessageId}/feedback", new { rating = 1 })).StatusCode);

        // The data export carries the conversation.
        var export = await ReadJson(await client.GetAsync("/api/users/me/export"), HttpStatusCode.OK);
        var exported = export.GetProperty("aiConversations");
        Assert.Equal(1, exported.GetArrayLength());
        Assert.Equal(4, exported[0].GetProperty("messages").GetArrayLength());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/ai/conversations/{conversationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/ai/conversations/{conversationId}")).StatusCode);
        Assert.Equal(0, await CountAsync(db => db.AiMessages.CountAsync()));
    }

    [Fact(DisplayName = "Valuation of one's own property is declined; comparison is deterministic")]
    public async Task ValuationAndComparison()
    {
        var owner = await _factory.SeedUserAsync("owner");
        var a = await _factory.SeedPropertyAsync(owner.Id);
        var b = await _factory.SeedPropertyAsync(owner.Id);
        var client = _factory.AuthedClient((await _factory.SeedUserAsync("asker")).AccessToken);

        var valuation = await ReadJson(await Send(client, "كم سعر بيتي؟"), HttpStatusCode.OK);
        Assert.Equal("out-of-scope", valuation.GetProperty("kind").GetString());

        var comparison = await ReadJson(await Send(client, "", compareIds: new[] { a, b }), HttpStatusCode.OK);
        Assert.Equal("comparison", comparison.GetProperty("kind").GetString());
        Assert.Equal(2, comparison.GetProperty("comparison").GetProperty("listings").GetArrayLength());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(client, "", compareIds: new[] { a })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(client, new string('x', 1001))).StatusCode);
    }

    [Fact(DisplayName = "Deleting an account deletes its assistant conversations")]
    public async Task AccountDeletionRemovesConversations()
    {
        var user = await _factory.SeedUserAsync("asker");
        var client = _factory.AuthedClient(user.AccessToken);
        await ReadJson(await Send(client, "مرحبا"), HttpStatusCode.OK);
        Assert.Equal(1, await CountAsync(db => db.AiConversations.CountAsync()));

        await _factory.InScopeAsync(async s =>
        {
            var removed = await s.GetRequiredService<IAiConversationRepository>().DeleteAllForUserAsync(user.Id);
            Assert.Equal(1, removed);
        });
        Assert.Equal(0, await CountAsync(db => db.AiMessages.CountAsync()));
    }
}

public sealed class HudhudAiDisabledTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();

    public async Task InitializeAsync() => await _factory.PrepareDatabaseAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact(DisplayName = "Switched off by default: status says so and messages answer 503 AI_DISABLED")]
    public async Task DisabledByDefault()
    {
        var client = _factory.CreateClient();
        var status = JsonDocument.Parse(await client.GetStringAsync("/api/ai/status")).RootElement;
        Assert.False(status.GetProperty("enabled").GetBoolean());

        var response = await client.PostAsJsonAsync("/api/ai/messages", new { text = "شقة", language = "ar" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("AI_DISABLED", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await _factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().AiUsageDays.CountAsync()));
    }
}
