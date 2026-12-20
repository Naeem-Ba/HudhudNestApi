using System.Net;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// How a sign-in's family is created, carried and ended (R-02), on a real PostgreSQL: the family ids themselves, tokens
/// issued before the FamilyId column existed ("legacy"), the session limit, and sign-out/refresh racing for real
/// (no ordering imposed; the ordered cases are in <see cref="SessionLockOrderingPostgresTests"/>).
/// </summary>
[Collection("AuthPostgres")]
public sealed class SessionFamilyLifecyclePostgresTests : SessionFamilyPostgresTestBase
{
    protected override Dictionary<string, string?> Settings => new()
    {
        ["Jwt:RefreshReuseGraceSeconds"] = "60",
        ["Jwt:MaxActiveSessions"] = "2",
    };

    // ───────────────────────── family ids ─────────────────────────

    [Fact(DisplayName = "A sign-in starts a family whose id is the token's own id; another sign-in starts another family")]
    public async Task Login_StartsAFamily()
    {
        var a = await LoginAsync();
        var b = await LoginAsync();

        var rowA = await RowOfAsync(a.Refresh);
        var rowB = await RowOfAsync(b.Refresh);

        Assert.Equal(rowA.Id, rowA.FamilyId);
        Assert.Equal(rowB.Id, rowB.FamilyId);
        Assert.NotEqual(rowA.FamilyId, rowB.FamilyId);
    }

    [Fact(DisplayName = "A refresh keeps the family of the token it rotates")]
    public async Task Refresh_KeepsTheFamily()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!;
        var third = (await RefreshAsync(second.Refresh)).Session!;

        var family = (await RowOfAsync(first.Refresh)).FamilyId;
        Assert.NotNull(family);
        Assert.Equal(family, (await RowOfAsync(second.Refresh)).FamilyId);
        Assert.Equal(family, (await RowOfAsync(third.Refresh)).FamilyId);
    }

    [Fact(DisplayName = "A replay inside the grace window hands out a sibling in the SAME family, never a new one")]
    public async Task GraceReplay_StaysInTheFamily()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!;
        var replay = await RefreshAsync(first.Refresh);

        Assert.Equal(HttpStatusCode.OK, replay.Status);
        Assert.NotEqual(second.Refresh, replay.Session!.Refresh);
        var family = (await RowOfAsync(first.Refresh)).FamilyId;
        Assert.Equal(family, (await RowOfAsync(replay.Session.Refresh)).FamilyId);
        Assert.Single((await RowsAsync()).Select(r => r.FamilyId).Distinct());
    }

    // ───────────────────────── tokens issued before FamilyId existed ─────────────────────────

    [Fact(DisplayName = "Legacy token (no family) that was never rotated: sign-out ends it")]
    public async Task Legacy_Logout_EndsTheToken()
    {
        var session = await LoginAsync();
        await MakeLegacyAsync(session.Refresh);

        using var answer = await LogoutAsync(session.Refresh, session.Access);

        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "Legacy token: its first rotation gives it and its successor a family, which later rotations keep")]
    public async Task Legacy_FirstRotation_AssignsTheFamily()
    {
        var session = await LoginAsync();
        await MakeLegacyAsync(session.Refresh);

        var second = (await RefreshAsync(session.Refresh)).Session!;

        var oldRow = await RowOfAsync(session.Refresh);
        Assert.NotNull(oldRow.FamilyId);
        Assert.Equal(oldRow.Id, oldRow.FamilyId); // a legacy token's family is its own id
        Assert.Equal(oldRow.FamilyId, (await RowOfAsync(second.Refresh)).FamilyId);

        var third = (await RefreshAsync(second.Refresh)).Session!;
        Assert.Equal(oldRow.FamilyId, (await RowOfAsync(third.Refresh)).FamilyId);
    }

    [Fact(DisplayName = "Legacy chain rotated BEFORE the deployment (no families): sign-out with the old token still ends its successor")]
    public async Task Legacy_ChainRotatedBeforeDeployment_LogoutEndsTheSuccessor()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!;
        await MakeLegacyAsync(first.Refresh, second.Refresh);

        using var answer = await LogoutAsync(first.Refresh, second.Access);

        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.False(await IsLiveAsync(second.Refresh));
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "Legacy chain: a replay inside the grace window is answered only while the successor is alive")]
    public async Task Legacy_GraceReplay_NeedsALiveSuccessor()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!;
        await MakeLegacyAsync(first.Refresh, second.Refresh);

        var allowed = await RefreshAsync(first.Refresh); // successor alive: the lost-answer case is still served

        Assert.Equal(HttpStatusCode.OK, allowed.Status);
        var family = (await RowOfAsync(first.Refresh)).FamilyId;
        Assert.NotNull(family);
        Assert.Equal(family, (await RowOfAsync(second.Refresh)).FamilyId); // the pair now ends together
        Assert.Equal(family, (await RowOfAsync(allowed.Session!.Refresh)).FamilyId);

        using var signOut = await LogoutAsync(second.Refresh, second.Access);
        Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "Legacy chain: after the successor was signed out a replay is refused, never resurrected")]
    public async Task Legacy_GraceReplay_AfterTheSuccessorEnded_IsRefused()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!;
        await MakeLegacyAsync(first.Refresh, second.Refresh);
        using (var signOut = await LogoutAsync(second.Refresh, second.Access))
        {
            Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);
        }

        var replay = await RefreshAsync(first.Refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.Status);
        Assert.Equal("REFRESH_TOKEN_REVOKED", replay.Code);
        Assert.Equal(0, await LiveCountAsync());
    }

    // ───────────────────────── session limit ─────────────────────────

    [Fact(DisplayName = "Session limit: pushing a sign-in out ends its whole family, siblings included")]
    public async Task SessionLimit_EvictsTheWholeFamily()
    {
        var deviceA = await LoginAsync();
        var a2 = (await RefreshAsync(deviceA.Refresh)).Session!;
        var a3 = (await RefreshAsync(deviceA.Refresh)).Session!.Refresh; // grace sibling of a2, same family
        Assert.True(await IsLiveAsync(a2.Refresh));
        Assert.True(await IsLiveAsync(a3));

        // F-14 (controlled remediation 2026-12-20): the limit (2 here) is on SESSIONS. A with its two sibling tokens is ONE
        // session, so the second device does not push it out (this test used to expect that, which is the token counting
        // that ended other devices' sessions). The third sign-in is the one that has to end the oldest session, and then
        // BOTH of A's tokens must go: that is what this test is about (siblings of an evicted sign-in).
        var deviceB = await LoginAsync();
        Assert.True(await IsLiveAsync(a2.Refresh));
        Assert.True(await IsLiveAsync(a3));
        Assert.True(await IsLiveAsync(deviceB.Refresh));

        var deviceC = await LoginAsync();

        Assert.False(await IsLiveAsync(a2.Refresh));
        Assert.False(await IsLiveAsync(a3), "a sibling of the evicted sign-in must not keep that device signed in");
        Assert.True(await IsLiveAsync(deviceB.Refresh));
        Assert.True(await IsLiveAsync(deviceC.Refresh));
        var answer = await RefreshAsync(a3);
        Assert.Equal("REFRESH_TOKEN_SUPERSEDED", answer.Code);
    }

    [Fact(DisplayName = "Session limit still counts tokens: the oldest sign-in is the only one pushed out, the limit is not changed")]
    public async Task SessionLimit_StillCountsTokens()
    {
        var a = await LoginAsync();
        var b = await LoginAsync();
        var c = await LoginAsync(); // limit 2: a goes, b and c stay

        Assert.False(await IsLiveAsync(a.Refresh));
        Assert.True(await IsLiveAsync(b.Refresh));
        Assert.True(await IsLiveAsync(c.Refresh));
        Assert.Equal(2, await LiveCountAsync());
    }

    [Fact(DisplayName = "Session limit: rotating the family that is in use never ends the token that was just issued")]
    public async Task SessionLimit_RotationNeverEvictsItsOwnFamily()
    {
        var a = await LoginAsync();
        var b = await LoginAsync();

        // a is the older sign-in; a refresh of it (with two tokens already live) must not end its own new token.
        var rotated = await RefreshAsync(a.Refresh);

        Assert.Equal(HttpStatusCode.OK, rotated.Status);
        Assert.True(await IsLiveAsync(rotated.Session!.Refresh));
        Assert.True(await IsLiveAsync(b.Refresh));
    }

    // ───────────────────────── real concurrency (order not imposed) ─────────────────────────

    [Fact(DisplayName = "Real concurrency: a refresh and a sign-out started together never leave a live token, over many rounds")]
    public async Task RefreshAndLogout_Together_NeverLeaveALiveToken()
    {
        const int rounds = 8; // the in-process limiter allows 10 sign-ins a minute per address
        for (var round = 0; round < rounds; round++)
        {
            var session = await LoginAsync();
            var refresh = RefreshAsync(session.Refresh);
            var logout = LogoutAsync(session.Refresh, session.Access);
            var refreshed = await refresh;
            using var answer = await logout;

            Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
            Assert.Contains(refreshed.Status, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });
            var family = (await RowOfAsync(session.Refresh)).FamilyId;
            Assert.Equal(0, (await RowsAsync()).Count(r => r.FamilyId == family && !r.IsRevoked && r.ExpiresAt > DateTime.UtcNow));
        }
    }
}
