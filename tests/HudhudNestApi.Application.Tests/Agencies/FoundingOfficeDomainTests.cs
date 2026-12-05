using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Agencies.Founding;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Application.Tests.Agencies;

public sealed class FoundingOfficeDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    private static Agency Office(int? governorate = 3)
    {
        var agency = Agency.Create("مكتب الشام", "sham", Guid.NewGuid(), "SY", Now);
        agency.GovernorateId = governorate;
        return agency;
    }

    [Fact]
    public void Grant_StartsActive_AndRecordsTheGovernorateAtThatTime()
    {
        var agency = Office(7);
        var (badge, history) = FoundingOfficeBadge.Grant(agency, Admin, Now);

        Assert.True(badge.IsActive);
        Assert.Equal(1, badge.GrantCount);
        Assert.Equal(7, badge.GrantedGovernorateId);
        Assert.Equal(FoundingOfficeEventType.Granted, history.Type);
        Assert.Equal(7, history.GovernorateIdAtTime);
        Assert.Null(history.Reason);
    }

    [Fact]
    public void Revoke_RequiresAReason_AndChangesNothingWhenItIsMissing()
    {
        var agency = Office();
        var (badge, _) = FoundingOfficeBadge.Grant(agency, Admin, Now);

        Assert.Throws<DomainException>(() => badge.Revoke(agency, Admin, "  ", Now));
        Assert.Throws<DomainException>(() => badge.Revoke(agency, Admin, new string('x', FoundingOfficeEvent.ReasonMaxLength + 1), Now));
        Assert.True(badge.IsActive);
    }

    [Fact]
    public void Revoke_ThenRegrant_KeepsFirstGrantDate_AndCountsGrants()
    {
        var agency = Office();
        var (badge, _) = FoundingOfficeBadge.Grant(agency, Admin, Now);

        var revoked = badge.Revoke(agency, Admin, "سبب", Now.AddDays(1));
        Assert.False(badge.IsActive);
        Assert.Equal("سبب", badge.RevocationReason);
        Assert.Equal(FoundingOfficeEventType.Revoked, revoked.Type);

        agency.GovernorateId = 9; // moved meanwhile
        var regrant = badge.Regrant(agency, Admin, Now.AddDays(2));

        Assert.True(badge.IsActive);
        Assert.Equal(2, badge.GrantCount);
        Assert.Equal(Now, badge.FirstGrantedAt);
        Assert.Equal(9, badge.GrantedGovernorateId);
        Assert.Equal(9, regrant.GovernorateIdAtTime);
        Assert.Null(badge.RevocationReason);
    }

    [Fact]
    public void CannotGrantTwiceWhileActive_OrRevokeWhenNotActive()
    {
        var agency = Office();
        var (badge, _) = FoundingOfficeBadge.Grant(agency, Admin, Now);

        Assert.Throws<DomainException>(() => badge.Regrant(agency, Admin, Now));
        badge.Revoke(agency, Admin, "سبب", Now);
        Assert.Throws<DomainException>(() => badge.Revoke(agency, Admin, "سبب", Now));
    }

    [Fact]
    public void Eligibility_NeedsVerificationAndAnActiveOffice_ButNotAGovernorate()
    {
        var agency = Office(governorate: null);
        Assert.Equal([FoundingOfficeEligibility.NotVerified], FoundingOfficeEligibility.Blockers(agency));

        agency.SetVerification(AgencyVerificationStatus.Verified, Admin, "سجل", Now);
        Assert.Empty(FoundingOfficeEligibility.Blockers(agency)); // no governorate is fine

        agency.Deactivate(Now);
        Assert.Equal([FoundingOfficeEligibility.NotActive], FoundingOfficeEligibility.Blockers(agency));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(FoundingOfficeRegionalTarget.MaxTarget + 1)]
    public void Target_RejectsOutOfRangeCounts(int count)
        => Assert.Throws<DomainException>(() => FoundingOfficeRegionalTarget.Create(1, count, Admin, Now));

    [Fact]
    public void Target_CanBeSetChangedAndCancelled()
    {
        var target = FoundingOfficeRegionalTarget.Create(1, 10, Admin, Now);
        Assert.Equal(10, target.TargetCount);
        target.Set(12, Admin, Now);
        Assert.Equal(12, target.TargetCount);
        target.Set(null, Admin, Now);
        Assert.Null(target.TargetCount);
    }

    [Theory]
    [InlineData(null, 5, "NoTarget")]
    [InlineData(10, 4, "Below")]
    [InlineData(10, 10, "Met")]
    [InlineData(10, 11, "Exceeded")]
    public void TargetState_IsAdvisoryText(int? target, int current, string expected)
        => Assert.Equal(expected, HudhudNestApi.Application.Agencies.Founding.FoundingOfficeTargetStates.Of(target, current));
}
