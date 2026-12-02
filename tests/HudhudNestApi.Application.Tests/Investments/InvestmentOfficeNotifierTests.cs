using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Application.Tests.Investments;

/// <summary>Audit D-02: the office hears the administrator's decision on its project.</summary>
public sealed class InvestmentOfficeNotifierTests
{
    private static (InvestmentOfficeNotifier Notifier, Mock<INotificationService> Notifications, InvestmentProject Project, Agency Agency, UserAccount Member)
        Build(bool creatorIsMember = true, bool withOffice = true)
    {
        var ownerId = Guid.NewGuid();
        var agency = Agency.Create("مكتب", $"office-{Guid.NewGuid():N}"[..20], ownerId, "SY", DateTime.UtcNow);
        var member = UserAccount.Create(Guid.NewGuid(), "A", "B", DateTime.UtcNow);
        if (creatorIsMember)
            member.JoinAgency(agency.Id, DateTime.UtcNow);

        var project = InvestmentProject.Create(
            Guid.NewGuid(), member.Id, "مشروع", "وصف كافٍ", InvestmentProjectType.Residential, "USD",
            withOffice ? agency.Id : null);

        var agencies = new Mock<IAgencyRepository>();
        agencies.Setup(x => x.GetByIdAsync(agency.Id, It.IsAny<CancellationToken>())).ReturnsAsync(agency);
        agencies.Setup(x => x.GetUserAccountAsync(member.Id, It.IsAny<CancellationToken>())).ReturnsAsync(member);

        var notifications = new Mock<INotificationService>();
        var notifier = new InvestmentOfficeNotifier(notifications.Object, agencies.Object, NullLogger<InvestmentOfficeNotifier>.Instance);
        return (notifier, notifications, project, agency, member);
    }

    private static void VerifySent(Mock<INotificationService> n, Guid recipient, NotificationType type, Guid projectId, Times times) =>
        n.Verify(x => x.NotifyInvestmentOfficeAsync(
            recipient, type, It.IsAny<NotificationText>(), projectId, It.IsAny<string>(), It.IsAny<CancellationToken>()), times);

    [Fact]
    public async Task Returned_GoesToTheOwnerAndTheCreatingMember()
    {
        var (notifier, notifications, project, agency, member) = Build();

        await notifier.NotifyReturnedAsync(project, "المستند غير واضح", default);

        VerifySent(notifications, agency.OwnerUserId, NotificationType.InvestmentOfficeReturned, project.Id, Times.Once());
        VerifySent(notifications, member.Id, NotificationType.InvestmentOfficeReturned, project.Id, Times.Once());
    }

    [Fact]
    public async Task AdministratorCreatedOnBehalf_IsNotNotified_OnlyTheOwner()
    {
        var (notifier, notifications, project, agency, admin) = Build(creatorIsMember: false);

        await notifier.NotifyApprovedAsync(project, default);

        VerifySent(notifications, agency.OwnerUserId, NotificationType.InvestmentOfficeApproved, project.Id, Times.Once());
        VerifySent(notifications, admin.Id, NotificationType.InvestmentOfficeApproved, project.Id, Times.Never());
    }

    [Fact]
    public async Task OwnerWhoCreatedIt_GetsOneNotice_NotTwo()
    {
        var (notifier, notifications, project, agency, _) = Build();
        var agencyOwnerCreated = InvestmentProject.Create(
            Guid.NewGuid(), agency.OwnerUserId, "مشروع", "وصف كافٍ", InvestmentProjectType.Residential, "USD", agency.Id);

        await notifier.NotifyPublishedAsync(agencyOwnerCreated, default);

        notifications.Verify(x => x.NotifyInvestmentOfficeAsync(
            agency.OwnerUserId, NotificationType.InvestmentOfficePublished, It.IsAny<NotificationText>(),
            agencyOwnerCreated.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task ProjectWithoutOffice_NotifiesNobody()
    {
        var (notifier, notifications, project, _, _) = Build(withOffice: false);

        await notifier.NotifyApprovedAsync(project, default);

        notifications.Verify(x => x.NotifyInvestmentOfficeAsync(
            It.IsAny<Guid>(), It.IsAny<NotificationType>(), It.IsAny<NotificationText>(),
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task AFailingNotice_NeverThrows()
    {
        var (notifier, notifications, project, _, _) = Build();
        notifications.Setup(x => x.NotifyInvestmentOfficeAsync(
                It.IsAny<Guid>(), It.IsAny<NotificationType>(), It.IsAny<NotificationText>(),
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("push down"));

        await notifier.NotifyReturnedAsync(project, "سبب", default);
    }
}
