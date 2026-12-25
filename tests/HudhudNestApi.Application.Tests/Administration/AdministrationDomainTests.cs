using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Application.Tests.Administration;

/// <summary>The two state machines of the design (section 12), every step in every state, without a database.</summary>
public sealed class AdministrationDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private static AdministrativeAssignment Assignment(int governorate = 1, DateTime? expires = null) =>
        AdministrativeAssignment.Create(Guid.NewGuid(), governorate, Guid.NewGuid(), expires, [], false, Now);

    private static AdministrativeAssignment In(AdministrativeAssignmentStatus status)
    {
        var a = Assignment();
        if (status == AdministrativeAssignmentStatus.Pending) return a;
        if (status == AdministrativeAssignmentStatus.Revoked) { a.Revoke("INCIDENT", Now); return a; }
        a.Activate(Now);
        if (status == AdministrativeAssignmentStatus.Suspended) a.Suspend(Now);
        if (status == AdministrativeAssignmentStatus.Replaced) a.ReplaceWith(Assignment(), "REPLACED", Now);
        return a;
    }

    [Theory]
    [InlineData(AdministrativeAssignmentStatus.Pending, true, false, true)]
    [InlineData(AdministrativeAssignmentStatus.Active, false, true, true)]
    [InlineData(AdministrativeAssignmentStatus.Suspended, true, false, true)]
    [InlineData(AdministrativeAssignmentStatus.Revoked, false, false, false)]
    [InlineData(AdministrativeAssignmentStatus.Replaced, false, false, false)]
    public void Assignment_AllowsOnlyTheStepsOfItsState(AdministrativeAssignmentStatus from, bool activate, bool suspend, bool revoke)
    {
        Check(activate, a => a.Activate(Now));
        Check(suspend, a => a.Suspend(Now));
        Check(revoke, a => a.Revoke("INCIDENT", Now));
        Check(from == AdministrativeAssignmentStatus.Active, a => a.ReplaceWith(Assignment(), "REPLACED", Now));

        void Check(bool allowed, Action<AdministrativeAssignment> step)
        {
            var a = In(from);
            Assert.Equal(from, a.Status);
            if (allowed) step(a);
            else
            {
                Assert.Equal("ASSIGNMENT_STATE", Assert.Throws<InvalidStateTransitionException>(() => step(a)).Code);
                Assert.Equal(from, a.Status);
            }
        }
    }

    [Fact]
    public void Assignment_GrantsNothing_UnlessActiveAndNotExpired()
    {
        foreach (var status in Enum.GetValues<AdministrativeAssignmentStatus>())
            Assert.Equal(status == AdministrativeAssignmentStatus.Active, In(status).IsEffective(Now));

        var limited = Assignment(expires: Now.AddHours(1));
        limited.Activate(Now);
        Assert.True(limited.IsEffective(Now.AddMinutes(59)));
        Assert.False(limited.IsEffective(Now.AddHours(1)));
        limited.Suspend(Now);
        Assert.Equal("ASSIGNMENT_EXPIRED", Assert.Throws<InvalidStateTransitionException>(() => limited.Activate(Now.AddHours(1))).Code);
    }

    [Fact]
    public void Assignment_RefusesSelfAssignment_AndAReplacementElsewhere()
    {
        var self = Guid.NewGuid();
        Assert.Throws<DomainException>(() => AdministrativeAssignment.Create(self, 1, self, null, [], false, Now));
        Assert.Throws<DomainException>(() => Assignment(expires: Now));
        Assert.Throws<DomainException>(() => In(AdministrativeAssignmentStatus.Active).ReplaceWith(Assignment(2), "REPLACED", Now));
    }

    private static ModerationCase Case(int score = 40) => ModerationCase.Open(
        new AdministrativeTarget(AdministrativeResourceType.Property, Guid.NewGuid()), "REPORT", ModerationRiskTier.Medium, score, "[]", "1", Now.AddHours(24), Now);

    [Fact]
    public void Case_OnceReferred_CannotBeTakenByAProvince()
    {
        var c = Case();
        c.Start(Guid.NewGuid());
        c.Refer("LEGAL");
        Assert.True(c.IsOpen);
        Assert.Null(c.AssignedToUserId);
        Assert.Throws<InvalidStateTransitionException>(() => c.Start(Guid.NewGuid()));
        Assert.Throws<InvalidStateTransitionException>(() => c.Refer("LEGAL"));

        c.Decide(Guid.NewGuid(), Now); // Central administration settles it.
        Assert.Throws<InvalidStateTransitionException>(() => c.Decide(Guid.NewGuid(), Now));
    }

    [Fact]
    public void Case_NeverLosesRisk_NorGainsTime()
    {
        var c = Case(score: 40);
        c.Raise(ModerationRiskTier.Low, 10, "[]", Now.AddHours(1));
        Assert.Equal((40, Now.AddHours(24)), (c.RiskScore, c.DueAt));
        c.Raise(ModerationRiskTier.Critical, 90, "[]", Now.AddHours(48));
        Assert.Equal((90, Now.AddHours(24)), (c.RiskScore, c.DueAt));
    }

    [Fact]
    public void Case_GoesBackToTheQueue_WhenItsReviewerLeaves()
    {
        var c = Case();
        c.Start(Guid.NewGuid());
        c.Unassign();
        Assert.Equal(ModerationCaseStatus.Open, c.Status);

        var referred = Case();
        referred.Refer("LEGAL");
        referred.Unassign();
        Assert.Equal(ModerationCaseStatus.Referred, referred.Status);
    }
}
