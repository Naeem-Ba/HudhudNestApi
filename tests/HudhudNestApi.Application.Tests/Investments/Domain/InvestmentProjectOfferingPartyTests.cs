using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Tests.Investments.Domain;

/// <summary>Audit 2026-12-01 (D-02/D-03): the offering office and the administrator's ownership verification.</summary>
public sealed class InvestmentProjectOfferingPartyTests
{
    private static InvestmentProject NewProject(Guid? agencyId, Guid? creator = null) =>
        InvestmentProject.Create(
            Guid.NewGuid(), creator ?? Guid.NewGuid(), "مشروع", "وصف كافٍ", InvestmentProjectType.Residential, "USD",
            offeringAgencyId: agencyId);

    [Fact]
    public void Create_RecordsOfficeAndCreator()
    {
        var creator = Guid.NewGuid();
        var agency = Guid.NewGuid();

        var project = NewProject(agency, creator);

        Assert.Equal(agency, project.OfferingAgencyId);
        Assert.Equal(creator, project.CreatorUserId);
        Assert.False(project.IsOwnershipVerified);
    }

    [Fact]
    public void VerifyOwnership_OnlyWhileUnderReview()
    {
        var project = NewProject(Guid.NewGuid());
        Assert.Throws<DomainException>(() => project.VerifyOwnership(Guid.NewGuid(), "x"));

        project.SubmitForReview();
        project.VerifyOwnership(Guid.NewGuid(), "  سند  ");

        Assert.True(project.IsOwnershipVerified);
        Assert.Equal("سند", project.OwnershipVerificationNote);
    }

    [Fact]
    public void VerifyOwnership_RequiresAnOffice()
    {
        var project = NewProject(null);
        project.SubmitForReview();

        Assert.Throws<DomainException>(() => project.VerifyOwnership(Guid.NewGuid(), null));
    }

    [Fact]
    public void Resubmitting_ClearsTheVerification()
    {
        var project = NewProject(Guid.NewGuid());
        project.SubmitForReview();
        project.VerifyOwnership(Guid.NewGuid(), "x");
        project.Reject("غير مكتمل");

        project.SubmitForReview();

        Assert.False(project.IsOwnershipVerified);
        Assert.Null(project.OwnershipVerifiedByUserId);
        Assert.Null(project.OwnershipVerificationNote);
    }

    [Fact]
    public void ChangingTheOffice_ClearsTheVerification_AndIsOnlyAllowedWhileEditable()
    {
        var project = NewProject(Guid.NewGuid());
        var other = Guid.NewGuid();
        project.AssignOfferingAgency(other);
        Assert.Equal(other, project.OfferingAgencyId);

        project.SubmitForReview();
        project.VerifyOwnership(Guid.NewGuid(), "x");
        Assert.Throws<DomainException>(() => project.AssignOfferingAgency(Guid.NewGuid()));
        Assert.True(project.IsOwnershipVerified);
    }
}
