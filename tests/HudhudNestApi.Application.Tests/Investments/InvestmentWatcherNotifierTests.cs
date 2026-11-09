using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Commands.AddInvestmentUpdate;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Tests.Investments;

/// <summary>QA Phase 25, P25-D07: people following an investment project hear about its updates.</summary>
public sealed class InvestmentWatcherNotifierTests
{
    private static InvestmentProject Project(bool published)
    {
        var project = InvestmentProject.Create(
            Guid.NewGuid(), Guid.NewGuid(), "مشروع", "وصف كافٍ", InvestmentProjectType.Residential, "USD");
        project.SubmitForReview();
        project.Approve();
        if (published)
        {
            project.Schedule(null);
            project.Publish();
        }
        return project;
    }

    private static (AddInvestmentUpdateCommandHandler Handler, Mock<INotificationService> Notifications)
        Build(InvestmentProject project, params Guid[] watchers)
    {
        var projects = new Mock<IInvestmentProjectRepository>();
        projects.Setup(x => x.GetByIdAsync(project.Id, It.IsAny<CancellationToken>())).ReturnsAsync(project);

        var watchlist = new Mock<IInvestmentWatchlistRepository>();
        watchlist
            .Setup(x => x.ListWatcherIdsAsync(project.Id, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(watchers);

        var notifications = new Mock<INotificationService>();
        var notifier = new InvestmentWatcherNotifier(
            notifications.Object, watchlist.Object, NullLogger<InvestmentWatcherNotifier>.Instance);

        var handler = new AddInvestmentUpdateCommandHandler(
            projects.Object,
            Mock.Of<IInvestmentUpdateRepository>(),
            Mock.Of<IUnitOfWork>(),
            notifier);

        return (handler, notifications);
    }

    [Fact]
    public async Task AddingAnUpdate_ToAPublishedProject_NotifiesEveryFollower_ExceptTheAuthor()
    {
        var project = Project(published: true);
        var author = Guid.NewGuid();
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var (handler, notifications) = Build(project, a, b, author);

        await handler.Handle(
            new AddInvestmentUpdateCommand(project.Id, "تقدّم الأعمال", "تم إنجاز 40%", InvestmentUpdateType.General, author),
            CancellationToken.None);

        foreach (var follower in new[] { a, b })
        {
            notifications.Verify(x => x.NotifyInvestmentProjectUpdatedAsync(
                follower, project.Id, project.Title, "تقدّم الأعمال", It.Is<string>(k => k.StartsWith("ipu:")), It.IsAny<CancellationToken>()),
                Times.Once);
        }
        notifications.Verify(x => x.NotifyInvestmentProjectUpdatedAsync(
            author, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AddingAnUpdate_ToAProjectThatIsNotPublished_NotifiesNobody()
    {
        var project = Project(published: false);
        var (handler, notifications) = Build(project, Guid.NewGuid());

        await handler.Handle(
            new AddInvestmentUpdateCommand(project.Id, "داخلي", "ملاحظة", InvestmentUpdateType.General, Guid.NewGuid()),
            CancellationToken.None);

        notifications.Verify(x => x.NotifyInvestmentProjectUpdatedAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AFailingNotification_NeverBreaksTheUpdate()
    {
        var project = Project(published: true);
        var (handler, notifications) = Build(project, Guid.NewGuid());
        notifications
            .Setup(x => x.NotifyInvestmentProjectUpdatedAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("push down"));

        var id = await handler.Handle(
            new AddInvestmentUpdateCommand(project.Id, "تحديث", "نص", InvestmentUpdateType.General, Guid.NewGuid()),
            CancellationToken.None);

        Assert.NotEqual(Guid.Empty, id);
    }
}
