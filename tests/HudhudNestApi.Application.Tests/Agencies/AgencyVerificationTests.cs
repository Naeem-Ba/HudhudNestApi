using FluentValidation.TestHelper;
using Moq;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Agencies.Verification;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Application.Tests.Agencies;

/// <summary>Administrative office verification: domain rules, the history row and the admin command.</summary>
public sealed class AgencyVerificationTests
{
    private static Agency NewAgency() => Agency.Create("مكتب الياسمين", "yasmin", Guid.NewGuid(), "SY", DateTime.UtcNow);

    [Fact]
    public void NewOffice_StartsUnverified_WithNoBadge()
    {
        var agency = NewAgency();

        Assert.Equal(AgencyVerificationStatus.Unverified, agency.VerificationStatus);
        Assert.False(agency.IsVerified);
        Assert.Null(agency.VerifiedAt);
        Assert.Null(agency.VerifiedByUserId);
    }

    [Fact]
    public void Verify_RecordsWhoAndWhen_AndReturnsTheHistoryRow()
    {
        var agency = NewAgency();
        var admin = Guid.NewGuid();
        var at = new DateTime(2026, 11, 16, 9, 0, 0, DateTimeKind.Utc);

        var history = agency.SetVerification(AgencyVerificationStatus.Verified, admin, "  سجل تجاري مطابق  ", at);

        Assert.True(agency.IsVerified);
        Assert.Equal(at, agency.VerifiedAt);
        Assert.Equal(admin, agency.VerifiedByUserId);
        Assert.Equal(agency.Id, history.AgencyId);
        Assert.Equal(AgencyVerificationStatus.Unverified, history.FromStatus);
        Assert.Equal(AgencyVerificationStatus.Verified, history.ToStatus);
        Assert.Equal(admin, history.ActorUserId);
        Assert.Equal("سجل تجاري مطابق", history.Reason);
        Assert.Equal(at, history.CreatedAt);
    }

    [Fact]
    public void Revoke_ClearsTheVerifiedStamp()
    {
        var agency = NewAgency();
        agency.SetVerification(AgencyVerificationStatus.Verified, Guid.NewGuid(), "ok", DateTime.UtcNow);

        var history = agency.SetVerification(AgencyVerificationStatus.Revoked, Guid.NewGuid(), "انتهى الترخيص", DateTime.UtcNow);

        Assert.False(agency.IsVerified);
        Assert.Null(agency.VerifiedAt);
        Assert.Null(agency.VerifiedByUserId);
        Assert.Equal(AgencyVerificationStatus.Verified, history.FromStatus);
    }

    [Fact]
    public void SameStatus_BlankReason_UnknownStatus_OrNoActor_ChangeNothing()
    {
        var agency = NewAgency();

        Assert.Throws<DomainException>(() => agency.SetVerification(AgencyVerificationStatus.Unverified, Guid.NewGuid(), "x", DateTime.UtcNow));
        Assert.Throws<DomainException>(() => agency.SetVerification(AgencyVerificationStatus.Verified, Guid.NewGuid(), "   ", DateTime.UtcNow));
        Assert.Throws<DomainException>(() => agency.SetVerification((AgencyVerificationStatus)99, Guid.NewGuid(), "x", DateTime.UtcNow));
        Assert.Throws<DomainException>(() => agency.SetVerification(AgencyVerificationStatus.Verified, Guid.Empty, "x", DateTime.UtcNow));
        Assert.Throws<DomainException>(() => agency.SetVerification(
            AgencyVerificationStatus.Verified, Guid.NewGuid(), new string('a', AgencyVerificationEvent.ReasonMaxLength + 1), DateTime.UtcNow));

        Assert.Equal(AgencyVerificationStatus.Unverified, agency.VerificationStatus);
        Assert.Null(agency.VerifiedAt);
    }

    [Fact]
    public async Task Command_StoresHistory_SavesOnce_AndWritesTheAuditLog()
    {
        var agency = NewAgency();
        var admin = Guid.NewGuid();
        var repo = new Mock<IAgencyRepository>();
        repo.Setup(r => r.GetByIdAsync(agency.Id, It.IsAny<CancellationToken>())).ReturnsAsync(agency);
        AgencyVerificationEvent? stored = null;
        repo.Setup(r => r.AddVerificationEventAsync(It.IsAny<AgencyVerificationEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AgencyVerificationEvent, CancellationToken>((e, _) => stored = e);
        var reader = new Mock<IAgencyDirectoryReader>();
        reader.Setup(r => r.GetForAdminAsync(agency.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdminAgencySummaryDto(agency.Id, agency.Name, agency.Slug, true,
                AgencyVerificationStatus.Verified, DateTime.UtcNow, null, null, null, null,
                agency.OwnerUserId, "Owner", 1, 0, agency.CreatedAt));
        var uow = new Mock<IUnitOfWork>();
        var audit = new Mock<IAuditLogService>();

        var handler = new SetAgencyVerificationCommandHandler(repo.Object, reader.Object, Mock.Of<HudhudNestApi.Application.Administration.IAdministrativeDecisionEngine>(), uow.Object, audit.Object);
        var result = await handler.Handle(
            new SetAgencyVerificationCommand(agency.Id, AgencyVerificationStatus.Verified, "تحقق من السجل", admin, "10.0.0.1"),
            CancellationToken.None);

        Assert.Equal(AgencyVerificationStatus.Verified, result.VerificationStatus);
        Assert.NotNull(stored);
        Assert.Equal(admin, stored!.ActorUserId);
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        audit.Verify(a => a.LogAsync(admin, AuditActions.AgencyVerificationChangedByAdmin, "10.0.0.1",
            It.Is<string?>(o => o!.Contains("Unverified")), It.Is<string?>(n => n!.Contains("Verified")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Command_UnknownOffice_IsNotFound_AndUnchangedStatus_IsAConflictWithACode()
    {
        var repo = new Mock<IAgencyRepository>();
        var handler = new SetAgencyVerificationCommandHandler(
            repo.Object, Mock.Of<IAgencyDirectoryReader>(), Mock.Of<HudhudNestApi.Application.Administration.IAdministrativeDecisionEngine>(),
            Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        await Assert.ThrowsAsync<NotFoundException>(() => handler.Handle(
            new SetAgencyVerificationCommand(Guid.NewGuid(), AgencyVerificationStatus.Verified, "x", Guid.NewGuid(), null),
            CancellationToken.None));

        var agency = NewAgency();
        repo.Setup(r => r.GetByIdAsync(agency.Id, It.IsAny<CancellationToken>())).ReturnsAsync(agency);
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => handler.Handle(
            new SetAgencyVerificationCommand(agency.Id, AgencyVerificationStatus.Unverified, "x", Guid.NewGuid(), null),
            CancellationToken.None));
        Assert.Equal("AGENCY_VERIFICATION_UNCHANGED", conflict.Code);
        repo.Verify(r => r.AddVerificationEventAsync(It.IsAny<AgencyVerificationEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Validator_RequiresAReason_AndAKnownStatus()
    {
        var validator = new SetAgencyVerificationCommandValidator();

        validator.TestValidate(new SetAgencyVerificationCommand(Guid.NewGuid(), AgencyVerificationStatus.Verified, " ", Guid.NewGuid(), null))
            .ShouldHaveValidationErrorFor(c => c.Reason);
        validator.TestValidate(new SetAgencyVerificationCommand(Guid.NewGuid(), (AgencyVerificationStatus)42, "x", Guid.NewGuid(), null))
            .ShouldHaveValidationErrorFor(c => c.Status);
        validator.TestValidate(new SetAgencyVerificationCommand(Guid.NewGuid(), AgencyVerificationStatus.Pending, "x", Guid.NewGuid(), null))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void DirectoryValidator_CapsPageSize_AndRating()
    {
        var validator = new SearchAgencyDirectoryQueryValidator();

        Assert.False(validator.Validate(new SearchAgencyDirectoryQuery(new AgencyDirectoryFilter(PageSize: 51))).IsValid);
        Assert.False(validator.Validate(new SearchAgencyDirectoryQuery(new AgencyDirectoryFilter(MinRating: 6))).IsValid);
        Assert.False(validator.Validate(new SearchAgencyDirectoryQuery(new AgencyDirectoryFilter(Page: 0))).IsValid);
        Assert.False(validator.Validate(new SearchAgencyDirectoryQuery(new AgencyDirectoryFilter(Search: new string('x', 101)))).IsValid);
        Assert.True(validator.Validate(new SearchAgencyDirectoryQuery(new AgencyDirectoryFilter(
            Search: "الشام", GovernorateId: 1, Deal: AgencyDirectoryDeal.Rent, VerifiedOnly: true, MinRating: 4,
            Sort: AgencyDirectorySort.TopRated))).IsValid);
    }
}
