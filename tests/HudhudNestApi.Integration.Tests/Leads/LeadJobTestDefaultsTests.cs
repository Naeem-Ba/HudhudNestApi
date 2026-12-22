using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// The lead escalation loop acts on every request in the shared test database on the real clock, so a test host must not run it
/// unless the test asks for it (see <c>LeadJobTestDefaults</c>).
/// </summary>
public sealed class LeadJobTestDefaultsTests
{
    private static async Task<bool> JobEnabledAsync(IReadOnlyDictionary<string, string?> settings)
    {
        using var factory = new InvestmentApiTestFactory(settings);
        return await factory.InScopeAsync(s => Task.FromResult(s.GetRequiredService<IOptions<LeadOptions>>().Value.EscalationJobEnabled));
    }

    [Fact]
    public async Task ATestHost_DoesNotRunTheEscalationLoopByDefault()
        => Assert.False(await JobEnabledAsync(new Dictionary<string, string?>()));

    [Fact]
    public async Task ATestThatNeedsTheLoop_CanSwitchItOnExplicitly()
        => Assert.True(await JobEnabledAsync(new Dictionary<string, string?> { ["Leads:EscalationJobEnabled"] = "true" }));
}
