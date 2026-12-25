using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Application.Tests.Administration;

/// <summary>The rules each regional record keeps by itself, before any service or database is involved.</summary>
public sealed class AdministrationEntityTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Person = Guid.NewGuid(), First = Guid.NewGuid(), Second = Guid.NewGuid();
    private static readonly IdentityEvidence Evidence = new(IdentityVerificationMethod.InPerson, " HR-1 ");

    private static void Refused(string code, Action step) =>
        Assert.Equal(code, Assert.Throws<InvalidStateTransitionException>(step).Code);

    // ── Access requests ──────────────────────────────────────────────────

    private static AdministrativeAccessRequest Request(bool approved = false)
    {
        var request = AdministrativeAccessRequest.Open(AccessRequestKind.MfaRecovery, Guid.NewGuid(), Person, First,
            AccessRequestChannel.PhoneCall, Evidence, null, true, Now);
        if (approved) request.Approve(Second, Evidence, "HASH", Now);
        return request;
    }

    [Fact]
    public void Access_NeedsTwoOtherPeople_AndAReference()
    {
        Assert.Throws<DomainException>(() => AdministrativeAccessRequest.Open(AccessRequestKind.FirstActivation, Guid.NewGuid(), Person, Person,
            AccessRequestChannel.InPerson, Evidence, null, false, Now));
        foreach (var reference in new[] { "  ", new string('x', AdministrativeAccessRequest.MaxReferenceLength + 1) })
            Assert.Throws<DomainException>(() => Request().Approve(Second, Evidence with { Reference = reference }, "HASH", Now));
        foreach (var approver in new[] { First, Person })
        {
            var request = Request();
            Assert.Throws<DomainException>(() => request.Approve(approver, Evidence, "HASH", Now));
            Assert.Equal(AccessRequestStatus.AwaitingSecondApproval, request.Status);
            Assert.Null(request.PermitHash);
        }
        Assert.Equal("HR-1", Request().FirstReference);
    }

    [Fact]
    public void Access_RunsOut_BeforeAndAfterTheSecondApproval()
    {
        var waiting = Request();
        var deadline = Now + AdministrativeAccessRequest.ApprovalWindow;
        Assert.False(waiting.IsExpired(deadline.AddSeconds(-1)));
        Assert.True(waiting.IsExpired(deadline));
        Refused("ACCESS_REQUEST_STATE", () => waiting.Approve(Second, Evidence, "HASH", deadline));

        var approved = Request(approved: true);
        Assert.Equal(Now + AdministrativeAccessRequest.PermitLifetime, approved.PermitExpiresAt);
        Refused("ACCESS_REQUEST_STATE", () => approved.Complete(Now + AdministrativeAccessRequest.PermitLifetime));
    }

    [Fact]
    public void Permit_WorksOnce()
    {
        Refused("ACCESS_REQUEST_STATE", () => Request().Complete(Now));

        var request = Request(approved: true);
        request.Complete(Now.AddMinutes(1));
        Assert.Equal(AccessRequestStatus.Completed, request.Status);
        Assert.False(request.IsOpen);
        Assert.False(request.IsExpired(Now.AddYears(1)));
        Refused("ACCESS_REQUEST_STATE", () => request.Complete(Now.AddMinutes(1)));
        Refused("ACCESS_REQUEST_STATE", () => request.Cancel("MISTAKE", Now));
        Refused("ACCESS_REQUEST_STATE", () => request.Approve(Second, Evidence, "HASH", Now));
    }

    [Fact]
    public void Permit_EndsWithTheFifthWrongCode()
    {
        Refused("ACCESS_REQUEST_STATE", () => Request().RegisterWrongPermit(Now));

        var request = Request(approved: true);
        for (var attempt = 1; attempt < AdministrativeAccessRequest.MaxFailedAttempts; attempt++)
            Assert.False(request.RegisterWrongPermit(Now));
        Assert.True(request.IsOpen);
        Assert.True(request.RegisterWrongPermit(Now));
        Assert.Equal((AccessRequestStatus.Cancelled, "PERMIT_ATTEMPTS"), (request.Status, request.EndReasonCode));
        Refused("ACCESS_REQUEST_STATE", () => request.Complete(Now));
    }

    // ── Decisions ────────────────────────────────────────────────────────

    private static AdministrativeDecision Decision(
        Guid? id = null, string action = "listings.hide", string reason = "SAFETY", string correlation = "c", Guid? key = null, string? hash = null) =>
        AdministrativeDecision.Record(id ?? Guid.NewGuid(), First, "Admin", null, null, action, AdministrativeResourceType.Property, Guid.NewGuid(), 1,
            "{}", "{}", reason, correlation, DecisionSource.AdminApi, Now, idempotencyKey: key, requestHash: hash);

    [Fact]
    public void Decision_IsNotRecorded_WithoutWhatMakesItReadable()
    {
        Assert.Throws<DomainException>(() => Decision(id: Guid.Empty));
        Assert.Throws<DomainException>(() => Decision(action: " "));
        Assert.Throws<DomainException>(() => Decision(reason: ""));
        Assert.Throws<DomainException>(() => Decision(key: Guid.NewGuid()));
        Assert.Throws<DomainException>(() => Decision(hash: "H"));

        var decision = Decision(correlation: new string('c', 200), key: Guid.NewGuid(), hash: "H");
        Assert.Equal(128, decision.CorrelationId.Length);
        Assert.Equal("RD-000000", decision.ReferenceNumber);
        Assert.Equal(AdministrativeDecisionReason.MaxLength,
            AdministrativeDecisionReason.For(decision.Id, new string('r', AdministrativeDecisionReason.MaxLength + 1)).ReasonText!.Length);
    }

    // ── Restrictions, cases, jurisdiction, referrals ─────────────────────

    [Theory]
    [InlineData(AdministrativeResourceType.Property)]
    [InlineData(AdministrativeResourceType.ShortStay)]
    [InlineData(AdministrativeResourceType.Agency)]
    [InlineData(AdministrativeResourceType.ServiceProvider)]
    public void Target_IsStoredInExactlyOneColumn(AdministrativeResourceType type)
    {
        var target = new AdministrativeTarget(type, Guid.NewGuid());
        var restriction = AdministrativeRestriction.Impose(target, RestrictionKind.Hidden, RestrictionAuthority.System, "PLAN", null, true, Now);
        var change = JurisdictionChange.Record(target, 1, 2, First, JurisdictionChangeActor.Owner, "OWNER_EDIT", null, Now);
        var opened = ModerationCase.Open(target, "REPORT", ModerationRiskTier.Low, 1, "[]", "1", Now, Now);

        Guid?[] expected = [target.PropertyId, target.ShortStayListingId, target.AgencyId, target.ServiceProviderId];
        Assert.Equal(target.Id, Assert.Single(expected, id => id is not null));
        Assert.Equal(expected, [restriction.PropertyId, restriction.ShortStayListingId, restriction.AgencyId, restriction.ServiceProviderId]);
        Assert.Equal(expected, [change.PropertyId, change.ShortStayListingId, change.AgencyId, change.ServiceProviderId]);
        Assert.Equal(target, opened.Target);
    }

    [Fact]
    public void Restriction_OfAPerson_NeedsItsDecision_AndIsLiftedOnce()
    {
        var target = new AdministrativeTarget(AdministrativeResourceType.Property, Guid.NewGuid());
        AdministrativeRestriction Impose(RestrictionAuthority by, Guid? decision, bool legacy = false) =>
            AdministrativeRestriction.Impose(target, RestrictionKind.Hidden, by, "SAFETY", decision, true, Now, legacy);

        Assert.Throws<DomainException>(() => Impose(RestrictionAuthority.Provincial, null));
        Assert.Throws<DomainException>(() => Impose(RestrictionAuthority.Central, null));
        Assert.True(Impose(RestrictionAuthority.Central, null, legacy: true).IsLegacy);
        Assert.Throws<DomainException>(() => new AdministrativeTarget(AdministrativeResourceType.Property, Guid.Empty).EnsureSupported());
        Assert.Throws<DomainException>(() => new AdministrativeTarget(AdministrativeResourceType.Assignment, Guid.NewGuid()).EnsureSupported());

        var restriction = Impose(RestrictionAuthority.Provincial, Guid.NewGuid());
        restriction.OwnerHidMeanwhile();
        Assert.False(restriction.WasPublishedBefore);
        var lifting = Guid.NewGuid();
        restriction.Lift(lifting, Now.AddHours(1));
        restriction.Lift(Guid.NewGuid(), Now.AddHours(2));
        Assert.False(restriction.IsActive);
        Assert.Equal((lifting, Now.AddHours(1)), (restriction.LiftedByDecisionId, restriction.LiftedAt));
    }

    [Fact]
    public void Case_IsCancelledOnlyWhileNobodyWorksOnIt()
    {
        ModerationCase Open() => ModerationCase.Open(new(AdministrativeResourceType.Property, Guid.NewGuid()), "REPORT", ModerationRiskTier.Low, 1, "[]", "1", Now, Now);
        var untouched = Open();
        untouched.Cancel(Now);
        Assert.Equal((ModerationCaseStatus.Cancelled, false), (untouched.Status, untouched.IsOpen));
        untouched.Raise(ModerationRiskTier.Critical, 90, "[]", Now);
        Assert.Equal(1, untouched.RiskScore);

        var taken = Open();
        taken.Start(First);
        taken.Cancel(Now);
        Assert.Equal(ModerationCaseStatus.InReview, taken.Status);
    }

    [Fact]
    public void Referral_NamesItsRelations_AndIsResolvedOnce()
    {
        ConflictOfInterestReferral Open(params string[] codes) => ConflictOfInterestReferral.Open(
            AdministrativeResourceType.Agency, Guid.NewGuid(), null, First, codes, ConflictReferralOrigin.Detected, "offices.approve", Now);
        Assert.Throws<DomainException>(() => Open());

        var referral = Open("REFERRAL_PAIR", "AGENCY_OWNER", "AGENCY_OWNER");
        Assert.Equal(["AGENCY_OWNER", "REFERRAL_PAIR"], referral.RelationCodes);
        referral.Resolve(Guid.NewGuid(), Now);
        Assert.Equal(ConflictReferralStatus.Resolved, referral.Status);
        Refused("REFERRAL_ALREADY_RESOLVED", () => referral.Resolve(Guid.NewGuid(), Now));
    }

    // ── What the existing entities gained ────────────────────────────────

    [Fact]
    public void Office_IsDecidedOnce_UntilTheDecisionIsReversed()
    {
        var office = Agency.Create("Office", "office", First, "SY", Now);
        Assert.True(office.IsApproved);
        Refused("AGENCY_APPROVAL_STATE", () => office.DecideApproval(true, Now)); // Nobody asked for a decision.
        Refused("AGENCY_APPROVAL_STATE", () => office.ReopenApproval(Now));

        office.RequireApproval();
        office.DecideApproval(false, Now);
        Assert.Equal((AgencyApprovalStatus.Rejected, Now), (office.ApprovalStatus, office.ApprovalDecidedAt));
        Refused("AGENCY_APPROVAL_STATE", () => office.DecideApproval(true, Now));
        Refused("AGENCY_APPROVAL_STATE", office.RequireApproval);

        office.ReopenApproval(Now);
        Refused("AGENCY_APPROVAL_STATE", () => office.ReopenApproval(Now));
        office.DecideApproval(true, Now);
        Assert.True(office.IsApproved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Listing_ComesBackAsItWas_AndKeepsTheReasonThatStillHolds(bool republish)
    {
        var property = Property.Create("Title", "Description", First, ListingType.ForSale);
        Check(property.TakeDown, property.ReassignTakeDown, () => property.RestoreFromTakeDown(republish), () => (property.TakenDownReason, property.IsTakenDown, property.IsPublished));

        var stay = ShortStayListing.Create(First, 1, "Title", "Description", 4, 2, 1, new TimeOnly(14, 0), new TimeOnly(11, 0), 34.9m, 35.9m);
        Check(stay.TakeDown, stay.ReassignTakeDown, () => stay.RestoreFromTakeDown(republish), () => (stay.TakenDownReason, stay.IsTakenDown, stay.IsPublished));

        void Check(Action<Guid, string> takeDown, Action<Guid, string> reassign, Action restore, Func<(string?, bool, bool)> state)
        {
            Assert.Throws<InvalidStateTransitionException>(() => reassign(Second, "Other"));
            takeDown(First, "Safety");
            Assert.Throws<DomainException>(() => reassign(Second, " "));
            Assert.Throws<DomainException>(() => reassign(Second, new string('x', ShortStayListing.MaxTakeDownReasonLength + 1)));
            reassign(Second, "Plan ended");
            Assert.Equal(("Plan ended", true, false), state());
            restore();
            Assert.Equal((null, false, republish), state());
        }
    }

    [Fact]
    public void Headquarters_AreFixedOnceTheReviewBegan()
    {
        var provider = ServiceProvider.Create(First, null, "Provider", null, null, null, Now);
        Assert.Throws<DomainException>(() => provider.SetHeadquarters(0, Now));
        provider.SetHeadquarters(3, Now);
        Assert.Equal(3, provider.HeadquartersGovernorateId);

        var application = ServiceProviderApplication.Submit(First, ServiceProviderApplicantType.Individual, "Provider", "Sami", "sami@example.com", null,
            [ServiceCategory.Cleaning], [2], "5 years", null, null, true, Now);
        Assert.Throws<DomainException>(() => application.DeclareHeadquarters(0));
        application.DeclareHeadquarters(2);
        application.Approve(Guid.NewGuid(), Second, Now);
        Refused("HEADQUARTERS_LOCKED", () => application.DeclareHeadquarters(4));
        Assert.Equal(2, application.HeadquartersGovernorateId);
    }
}
