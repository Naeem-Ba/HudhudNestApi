using System.Runtime.CompilerServices;

namespace HudhudNestApi.Integration.Tests.TestInfrastructure;

/// <summary>
/// Keeps the lead escalation background loop off in every test host of this assembly unless a test switches it on itself.
/// </summary>
/// <remarks>
/// The loop runs <c>LeadEscalationService</c> (grace closing, notice repair, escalation) against the database it is given. Tests share one
/// database and several of them move their own clock (to a fixed date, or minutes ahead), so a pass from any host that was left on its
/// default would act on another test's requests on the real clock: it can close a request whose grace period "expired" on the real clock
/// and record a second customer notice that the test's own notifier never saw. Environment variables are the lowest configuration source
/// every factory reads, so this one default covers all of them, and a test that needs the loop sets
/// <c>Leads:EscalationJobEnabled=true</c> in its own in-memory configuration, which overrides it.
/// </remarks>
internal static class LeadJobTestDefaults
{
#pragma warning disable CA2255 // The module initializer runs before any factory builds a host; a static constructor would not guarantee that.
    [ModuleInitializer]
    internal static void SwitchTheEscalationLoopOff() => Environment.SetEnvironmentVariable("Leads__EscalationJobEnabled", "false");
#pragma warning restore CA2255
}
