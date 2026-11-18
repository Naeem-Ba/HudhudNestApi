using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Valuation;
using Moq;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Pricing;
using HudhudNestApi.Application.Valuation.Commands.CreateValuationInquiry;
using HudhudNestApi.Application.Valuation.DTOs;
using HudhudNestApi.Application.Valuation.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Pricing;
using HudhudNestApi.Domain.Valuation.Entities;
using HudhudNestApi.Domain.Valuation.Enums;

namespace HudhudNestApi.Application.Tests.Valuation;

/// <summary>
/// CreateValuationInquiryCommandHandler's orchestration: the automatic estimate comes from the area price statistics
/// (GetPriceEstimateQuery), office matching runs only when that estimate is not available and the office path is on,
/// and the inquiry's status reflects what happened. Moq, MockBehavior.Strict, like this module's other handler tests.
/// </summary>
public sealed class CreateValuationInquiryCommandHandlerTests
{
    private readonly Mock<INotificationService> _notifications = new();

    [Fact]
    public async Task Handle_EstimateAvailable_CompletesImmediately_NeverRunsOfficeMatching()
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build();

        var estimate = Available();
        SetupMediator(mediator, estimate);
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await handler.Handle(SaleCommand() with { CurrencyCode = "EUR" }, CancellationToken.None);

        Assert.Equal(ValuationInquiryStatus.Completed, result.Status);
        Assert.False(result.RequiresOfficeValuation);
        Assert.Equal(0, result.OfficeMatchCount);
        Assert.Same(estimate, result.Estimate);

        // The estimate is asked for with the inquiry's own data and the chosen currency.
        mediator.Verify(x => x.Send(
            It.Is<GetPriceEstimateQuery>(q => q.Kind == PriceKind.Sale && q.GovernorateId == 1 && q.DistrictId == 10
                && q.PropertyTypeId == 2 && q.AreaSqm == 120m && q.CurrencyCode == "EUR"),
            It.IsAny<CancellationToken>()), Times.Once);

        officeMatching.VerifyNoOtherCalls();
        invitations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_RentRequest_AsksForTheRentEstimate()
    {
        var (handler, inquiries, _, _, mediator, unitOfWork) = Build();

        SetupMediator(mediator, Available(kind: PriceKind.Rent));
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        await handler.Handle(SaleCommand() with { RequestType = ListingType.ForRent }, CancellationToken.None);

        mediator.Verify(x => x.Send(It.Is<GetPriceEstimateQuery>(q => q.Kind == PriceKind.Rent), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void LegacyFastPath_IsTheSameEstimate_WithItsCurrencyAndNoServerText()
    {
        var estimate = Available();

        var legacy = CreateValuationInquiryCommandHandler.ToLegacyFastPath(Guid.NewGuid(), estimate, requiresOffice: false);

        Assert.True(legacy.HasComparableListings);
        Assert.Equal(estimate.SampleCount, legacy.ComparableCount);
        Assert.Equal(estimate.Low, legacy.MinPrice);
        Assert.Equal(estimate.High, legacy.MaxPrice);
        Assert.Equal(estimate.Mid, legacy.AveragePrice);
        Assert.Equal(estimate.Mid, legacy.MedianPrice);
        Assert.Equal("USD", legacy.Source);
        Assert.Equal(ValuationMatchLevel.District, legacy.MatchLevel);
        Assert.Null(legacy.Disclaimer);
        Assert.Null(legacy.Message);
    }

    [Fact]
    public void LegacyFastPath_WhenNotAvailable_ShowsNoNumbers()
    {
        var legacy = CreateValuationInquiryCommandHandler.ToLegacyFastPath(Guid.NewGuid(), NotAvailable(), requiresOffice: true);

        Assert.False(legacy.HasComparableListings);
        Assert.Equal(0, legacy.ComparableCount);
        Assert.Null(legacy.MinPrice);
        Assert.Null(legacy.AveragePrice);
        Assert.Equal(string.Empty, legacy.Source);
        Assert.True(legacy.RequiresOfficeValuation);
    }

    [Fact]
    public async Task Handle_EstimateNotAvailable_RunsOfficeMatching_AndPersistsSelectedInvitations()
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build();

        SetupMediator(mediator, NotAvailable());
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var selectedAgencyId = Guid.NewGuid();
        officeMatching
            .Setup(x => x.MatchOfficesAsync(It.IsAny<Guid>(), 1, 10, 100, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OfficeMatchingResult
            {
                InquiryId = Guid.NewGuid(),
                SelectedOffices =
                [
                    new OfficeMatch
                    {
                        AgencyId = selectedAgencyId,
                        MatchLevel = ValuationMatchLevel.District,
                        Invitation = ValuationOfficeInvitation.Create(selectedAgencyId, Guid.NewGuid(), ValuationMatchLevel.District, DateTime.UtcNow),
                    },
                ],
                HasMinimumCoverage = false,
                InsufficientOfficeCoverage = true,
                MatchingCompleted = true,
            });
        invitations
            .Setup(x => x.AddRangeAsync(It.IsAny<IEnumerable<ValuationOfficeInvitation>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await handler.Handle(SaleCommand(), CancellationToken.None);

        Assert.Equal(ValuationInquiryStatus.AwaitingOfficeResponses, result.Status);
        Assert.True(result.OfficesRequested);
        Assert.True(result.RequiresOfficeValuation);
        Assert.False(result.Estimate.Available);
        Assert.Equal(1, result.OfficeMatchCount);
        Assert.False(result.HasMinimumOfficeCoverage);
        Assert.True(result.InsufficientOfficeCoverage);
        Assert.False(result.MatchedNeighboringGovernorate);

        invitations.Verify(
            x => x.AddRangeAsync(
                It.Is<IEnumerable<ValuationOfficeInvitation>>(list => list.Single().AgencyId == selectedAgencyId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_OfficeMatchIncludesNeighboringGovernorate_SetsDisclosureFlag()
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build();

        SetupMediator(mediator, NotAvailable());
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var agencyId = Guid.NewGuid();
        officeMatching
            .Setup(x => x.MatchOfficesAsync(It.IsAny<Guid>(), 1, null, null, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OfficeMatchingResult
            {
                InquiryId = Guid.NewGuid(),
                SelectedOffices =
                [
                    new OfficeMatch
                    {
                        AgencyId = agencyId,
                        MatchLevel = ValuationMatchLevel.GovernorateNeighboring,
                        Invitation = ValuationOfficeInvitation.Create(agencyId, Guid.NewGuid(), ValuationMatchLevel.GovernorateNeighboring, DateTime.UtcNow),
                    },
                ],
                HasMinimumCoverage = false,
                InsufficientOfficeCoverage = true,
                MatchingCompleted = true,
            });
        invitations.Setup(x => x.AddRangeAsync(It.IsAny<IEnumerable<ValuationOfficeInvitation>>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var result = await handler.Handle(
            SaleCommand() with { DistrictId = null, NeighborhoodId = null }, CancellationToken.None);

        Assert.True(result.MatchedNeighboringGovernorate);
    }

    // While no office can see or answer an invitation, a request is never sent to offices: it is completed when the
    // estimate answered it and closed at once when it did not.
    [Theory]
    [InlineData(true, ValuationInquiryStatus.Completed)]
    [InlineData(false, ValuationInquiryStatus.Expired)]
    public async Task Handle_OfficePathOff_InvitesNoOffice_AndClosesTheRequestAtOnce(bool estimateAvailable, ValuationInquiryStatus expected)
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build(officePathEnabled: false);

        SetupMediator(mediator, estimateAvailable ? Available() : NotAvailable());
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await handler.Handle(SaleCommand(), CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Equal(!estimateAvailable, result.RequiresOfficeValuation);
        Assert.False(result.OfficePathAvailable);
        Assert.Equal(0, result.OfficeMatchCount);
        officeMatching.VerifyNoOtherCalls();
        invitations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_EstimateAvailable_StampsResultReady_SoTheSweepNeverSaysOfficesAnswered()
    {
        var (handler, inquiries, _, _, mediator, unitOfWork) = Build();

        ValuationInquiry? saved = null;
        SetupMediator(mediator, Available());
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>()))
            .Callback<ValuationInquiry, CancellationToken>((i, _) => saved = i)
            .Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        await handler.Handle(SaleCommand(), CancellationToken.None);

        Assert.NotNull(saved!.ResultReadyNotifiedAt);
    }

    // Local offices know their area even when there is an estimate; a signed-in customer may ask for their opinion too.
    [Fact]
    public async Task Handle_EstimateAvailable_AndOfficeOpinionRequested_InvitesOffices_AndNotifiesEachOwner()
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build();

        var estimate = Available();
        SetupMediator(mediator, estimate);
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var offices = SetupOffices(officeMatching, invitations, count: 3);

        var result = await handler.Handle(SaleCommand() with { RequestOfficeOpinion = true }, CancellationToken.None);

        Assert.Equal(ValuationInquiryStatus.AwaitingOfficeResponses, result.Status);
        Assert.True(result.OfficesRequested);
        Assert.Equal(3, result.OfficeMatchCount);
        Assert.False(result.RequiresOfficeValuation);
        Assert.Same(estimate, result.Estimate);
        foreach (var office in offices)
        {
            _notifications.Verify(x => x.NotifyValuationOfficeInvitedAsync(
                office.OwnerUserId, office.Invitation.Id, result.InquiryId, It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    [Fact]
    public async Task Handle_EstimateAvailable_WithoutOfficeOpinion_InvitesNoOffice()
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build();

        SetupMediator(mediator, Available());
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await handler.Handle(SaleCommand(), CancellationToken.None);

        Assert.False(result.OfficesRequested);
        officeMatching.VerifyNoOtherCalls();
        invitations.VerifyNoOtherCalls();
        _notifications.VerifyNoOtherCalls();
    }

    // A guest could never receive an office answer, so no office is bothered for one.
    [Theory]
    [InlineData(true, false, ValuationInquiryStatus.Completed)]
    [InlineData(false, false, ValuationInquiryStatus.Expired)]
    [InlineData(true, true, ValuationInquiryStatus.Completed)]
    public async Task Handle_Guest_NeverInvitesOffices(bool estimateAvailable, bool opinionRequested, ValuationInquiryStatus expected)
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build();

        SetupMediator(mediator, estimateAvailable ? Available() : NotAvailable());
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await handler.Handle(
            SaleCommand() with { RequesterId = null, RequestOfficeOpinion = opinionRequested }, CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.False(result.OfficePathAvailable);
        Assert.False(result.OfficesRequested);
        officeMatching.VerifyNoOtherCalls();
        invitations.VerifyNoOtherCalls();
    }

    // No office anywhere near: the request must not sit open for 24h waiting for nobody.
    [Theory]
    [InlineData(true, ValuationInquiryStatus.Completed)]
    [InlineData(false, ValuationInquiryStatus.Expired)]
    public async Task Handle_OfficesWantedButNoneFound_ClosesTheRequestAtOnce(bool estimateAvailable, ValuationInquiryStatus expected)
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build();

        SetupMediator(mediator, estimateAvailable ? Available() : NotAvailable());
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        SetupOffices(officeMatching, invitations, count: 0);

        var result = await handler.Handle(SaleCommand() with { RequestOfficeOpinion = true }, CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.False(result.OfficesRequested);
        Assert.True(result.InsufficientOfficeCoverage);
        invitations.Verify(x => x.AddRangeAsync(It.IsAny<IEnumerable<ValuationOfficeInvitation>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_OfficeNotificationFails_TheRequestStillSucceeds()
    {
        var (handler, inquiries, invitations, officeMatching, mediator, unitOfWork) = Build();

        SetupMediator(mediator, NotAvailable());
        inquiries.Setup(x => x.AddAsync(It.IsAny<ValuationInquiry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        SetupOffices(officeMatching, invitations, count: 2);
        _notifications
            .Setup(x => x.NotifyValuationOfficeInvitedAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("push down"));

        var result = await handler.Handle(SaleCommand(), CancellationToken.None);

        Assert.Equal(ValuationInquiryStatus.AwaitingOfficeResponses, result.Status);
        Assert.True(result.OfficesRequested);
        _notifications.Verify(x => x.NotifyValuationOfficeInvitedAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ── Helpers ──────────────────────────────────────────────────

    private static CreateValuationInquiryCommand SaleCommand() => new(
        RequesterId: Guid.NewGuid(), GovernorateId: 1, DistrictId: 10, NeighborhoodId: 100,
        PropertyTypeId: 2, Area: 120m, Rooms: 3, RequestType: ListingType.ForSale);

    private static PriceEstimateDto Available(PriceKind kind = PriceKind.Sale) => new(
        true, null, kind, "USD", 96_000m, 120_000m, 150_000m, 800m, 1_000m, 1_250m, 12,
        nameof(EstimateBasis.DistrictAndType), nameof(EstimateConfidence.Low),
        new DateTime(2026, 11, 18, 6, 0, 0, DateTimeKind.Utc), new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc));

    private static PriceEstimateDto NotAvailable() => new(
        false, "not_enough_data", PriceKind.Sale, "USD", null, null, null, null, null, null, 0, null, null, null, null, null);

    private static IReadOnlyList<OfficeMatch> SetupOffices(
        Mock<IOfficeMatchingService> officeMatching, Mock<IValuationOfficeInvitationRepository> invitations, int count)
    {
        var offices = Enumerable.Range(0, count).Select(_ =>
        {
            var agencyId = Guid.NewGuid();
            return new OfficeMatch
            {
                AgencyId = agencyId,
                OwnerUserId = Guid.NewGuid(),
                MatchLevel = ValuationMatchLevel.District,
                Invitation = ValuationOfficeInvitation.Create(agencyId, Guid.NewGuid(), ValuationMatchLevel.District, DateTime.UtcNow),
            };
        }).ToList();

        officeMatching
            .Setup(x => x.MatchOfficesAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OfficeMatchingResult
            {
                InquiryId = Guid.NewGuid(),
                SelectedOffices = offices,
                HasMinimumCoverage = count >= 3,
                InsufficientOfficeCoverage = count < 3,
                MatchingCompleted = true,
            });
        invitations
            .Setup(x => x.AddRangeAsync(It.IsAny<IEnumerable<ValuationOfficeInvitation>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        return offices;
    }

    private static void SetupMediator(Mock<IMediator> mediator, PriceEstimateDto estimate)
        => mediator
            .Setup(x => x.Send(It.IsAny<GetPriceEstimateQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(estimate);

    private (
        CreateValuationInquiryCommandHandler Handler,
        Mock<IValuationInquiryRepository> Inquiries,
        Mock<IValuationOfficeInvitationRepository> Invitations,
        Mock<IOfficeMatchingService> OfficeMatching,
        Mock<IMediator> Mediator,
        Mock<IUnitOfWork> UnitOfWork) Build(bool officePathEnabled = true)
    {
        var inquiries = new Mock<IValuationInquiryRepository>(MockBehavior.Strict);
        var invitations = new Mock<IValuationOfficeInvitationRepository>(MockBehavior.Strict);
        var officeMatching = new Mock<IOfficeMatchingService>(MockBehavior.Strict);
        var mediator = new Mock<IMediator>(MockBehavior.Strict);
        var unitOfWork = new Mock<IUnitOfWork>(MockBehavior.Strict);

        var handler = new CreateValuationInquiryCommandHandler(
            inquiries.Object,
            invitations.Object,
            officeMatching.Object,
            mediator.Object,
            unitOfWork.Object,
            TimeProvider.System,
            NullLogger<CreateValuationInquiryCommandHandler>.Instance,
            Options.Create(new ValuationOptions { OfficePathEnabled = officePathEnabled }),
            _notifications.Object);

        return (handler, inquiries, invitations, officeMatching, mediator, unitOfWork);
    }
}
