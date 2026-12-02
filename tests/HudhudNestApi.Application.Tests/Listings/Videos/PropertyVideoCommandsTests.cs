using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HudhudNestApi.Application.Common.Enums;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Listings.Videos;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Tests.Listings.Videos;

/// <summary>
/// The three video commands against an in-memory repository and a fake media store: no mock of the rules
/// themselves, only of the outside world. Real Cloudinary is not reachable from the build, see the staging check.
/// </summary>
public sealed class PropertyVideoCommandsTests
{
    private sealed class MemoryRepo : IPropertyVideoRepository
    {
        public List<PropertyVideo> Rows { get; } = [];
        public Task<PropertyVideo?> GetAsync(Guid propertyId, Guid videoId, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(v => v.PropertyId == propertyId && v.Id == videoId));
        public Task<IReadOnlyList<PropertyVideo>> GetAllOfPropertyAsync(Guid propertyId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PropertyVideo>>(Rows.Where(v => v.PropertyId == propertyId).ToList());
        public Task<int> CountSessionsSinceAsync(Guid propertyId, DateTime sinceUtc, CancellationToken ct = default)
            => Task.FromResult(SessionsToday);
        public int SessionsToday { get; set; }
        public void Add(PropertyVideo video) => Rows.Add(video);
        public void Remove(PropertyVideo video) => Rows.Remove(video);
    }

    private sealed class Fixture
    {
        public readonly Guid PropertyId = Guid.NewGuid();
        public readonly Guid UserId = Guid.NewGuid();
        public readonly MemoryRepo Repo = new();
        public readonly Mock<IMediaStorageService> Storage = new();
        public readonly Mock<IPropertyOwnershipService> Ownership = new();
        public readonly Mock<IUnitOfWork> Uow = new();
        public readonly Mock<IMediaFolderBuilder> Folders = new();
        public readonly List<string> Deleted = [];
        public VideoAssetInfo? Stored;
        public bool DeleteFails;

        public Fixture()
        {
            Folders.Setup(f => f.BuildFolder(It.IsAny<MediaEntityType>(), It.IsAny<Guid>(), It.IsAny<string>()))
                .Returns("hudhudnest/properties/x/video");
            Storage.Setup(s => s.CreateVideoUploadTicket(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>()))
                .Returns((string folder, string name, TimeSpan _) =>
                    new VideoUploadTicket("https://up", "key", 1, "sig", $"{folder}/{name}", "mp4"));
            Storage.Setup(s => s.BuildVideoPosterUrl(It.IsAny<string>())).Returns<string>(id => $"https://cdn/{id}.jpg");
            Storage.Setup(s => s.GetVideoAssetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string id, CancellationToken _) => Stored is null ? null : Stored with { PublicId = id });
            Storage.Setup(s => s.DeleteVideoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string id, CancellationToken _) =>
                {
                    if (DeleteFails) throw new InvalidOperationException("store down");
                    Deleted.Add(id);
                    return Task.CompletedTask;
                });
            Uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        }

        public CreatePropertyVideoUploadSessionCommandHandler Create() => new(
            Ownership.Object, Repo, Storage.Object, Folders.Object, Uow.Object,
            NullLogger<CreatePropertyVideoUploadSessionCommandHandler>.Instance);

        public ConfirmPropertyVideoCommandHandler Confirm() => new(
            Ownership.Object, Repo, Storage.Object, Uow.Object, NullLogger<ConfirmPropertyVideoCommandHandler>.Instance);

        public DeletePropertyVideoCommandHandler Delete() => new(
            Ownership.Object, Repo, Storage.Object, Uow.Object, NullLogger<DeletePropertyVideoCommandHandler>.Instance);

        public async Task<PropertyVideoUploadSessionDto> StartAsync()
            => await Create().Handle(new CreatePropertyVideoUploadSessionCommand(PropertyId, UserId), default);

        public Task<PropertyVideoDto> ConfirmAsync(Guid sessionId)
            => Confirm().Handle(new ConfirmPropertyVideoCommand(PropertyId, sessionId, UserId), default);
    }

    private static VideoAssetInfo Good() => new("x", "https://cdn/v.mp4", 30_000_000, 90, "mp4", "h264", "aac", 1280, 720);

    [Fact]
    public async Task Session_SignsForTheOwner_AndStoresOnePendingRow_NothingShownYet()
    {
        var f = new Fixture();
        var session = await f.StartAsync();

        Assert.Single(f.Repo.Rows);
        Assert.Equal(PropertyVideoStatus.Pending, f.Repo.Rows[0].Status);
        Assert.Equal(session.SessionId, f.Repo.Rows[0].Id);
        Assert.Equal(100_000_000, session.MaxBytes);
        Assert.Equal(180, session.MaxDurationSeconds);
        Assert.Equal("mp4", session.AllowedFormats);
        f.Ownership.Verify(o => o.EnsureOwnerAsync(f.PropertyId, f.UserId, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Session_ForSomeoneElsesListing_IsRefused_AndCreatesNothing()
    {
        var f = new Fixture();
        f.Ownership.Setup(o => o.EnsureOwnerAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("not yours"));

        await Assert.ThrowsAsync<ForbiddenException>(() => f.StartAsync());
        Assert.Empty(f.Repo.Rows);
        f.Storage.Verify(s => s.CreateVideoUploadTicket(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>()), Times.Never);
    }

    [Fact]
    public async Task Session_StopsAfterTheDailyCap()
    {
        var f = new Fixture { Repo = { SessionsToday = PropertyVideoPolicy.MaxUploadSessionsPerPropertyPerDay } };
        var ex = await Assert.ThrowsAsync<ConflictException>(() => f.StartAsync());
        Assert.Equal(PropertyVideoPolicy.UploadLimit, ex.Code);
        Assert.Empty(f.Repo.Rows);
    }

    [Fact]
    public async Task Session_ReplacesAnUnfinishedEarlierAttempt_AndDeletesItsFile()
    {
        var f = new Fixture();
        var first = await f.StartAsync();
        var firstPublicId = f.Repo.Rows[0].PublicId;

        var second = await f.StartAsync();

        Assert.Single(f.Repo.Rows);
        Assert.Equal(second.SessionId, f.Repo.Rows[0].Id);
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.Contains(firstPublicId, f.Deleted);
    }

    [Fact]
    public async Task Confirm_ValidFile_BecomesTheReadyVideo_WithServerReadFacts()
    {
        var f = new Fixture { Stored = Good() };
        var session = await f.StartAsync();

        var dto = await f.ConfirmAsync(session.SessionId);

        var row = Assert.Single(f.Repo.Rows);
        Assert.Equal(PropertyVideoStatus.Ready, row.Status);
        Assert.Equal(90, row.DurationSeconds);
        Assert.Equal(30_000_000, row.SizeBytes);
        Assert.Equal("h264", row.VideoCodec);
        Assert.Equal("https://cdn/v.mp4", dto.Url);
        Assert.NotNull(dto.PosterUrl);
        Assert.Empty(f.Deleted);
    }

    [Theory]
    [InlineData(181, 1_000_000, "mp4", "h264", PropertyVideoPolicy.TooLong)]
    [InlineData(60, 100_000_001, "mp4", "h264", PropertyVideoPolicy.TooLarge)]
    [InlineData(60, 1_000_000, "mov", "h264", PropertyVideoPolicy.BadFormat)]
    [InlineData(60, 1_000_000, "mp4", "hevc", PropertyVideoPolicy.BadCodec)]
    public async Task Confirm_InvalidFile_IsDeletedFromTheStore_RowRemoved_NothingShown(
        double seconds, long bytes, string format, string codec, string expectedCode)
    {
        var f = new Fixture { Stored = new VideoAssetInfo("x", "u", bytes, seconds, format, codec, "aac", null, null) };
        var session = await f.StartAsync();
        var publicId = f.Repo.Rows[0].PublicId;

        var ex = await Assert.ThrowsAsync<ValidationException>(() => f.ConfirmAsync(session.SessionId));

        Assert.Contains(expectedCode, ex.ErrorCodes["Video"]);
        Assert.Empty(f.Repo.Rows);
        Assert.Contains(publicId, f.Deleted);
    }

    [Fact]
    public async Task Confirm_WhenNothingWasUploaded_IsRefused_AsNotUploaded()
    {
        var f = new Fixture { Stored = null };
        var session = await f.StartAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => f.ConfirmAsync(session.SessionId));

        Assert.Contains(PropertyVideoPolicy.NotFound, ex.ErrorCodes["Video"]);
        Assert.Empty(f.Repo.Rows);
    }

    [Fact]
    public async Task Confirm_TwiceWithTheSameSession_ChangesNothingTheSecondTime()
    {
        var f = new Fixture { Stored = Good() };
        var session = await f.StartAsync();
        var first = await f.ConfirmAsync(session.SessionId);

        var second = await f.ConfirmAsync(session.SessionId);

        Assert.Equal(first, second);
        Assert.Single(f.Repo.Rows);
        f.Storage.Verify(s => s.GetVideoAssetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Empty(f.Deleted);
    }

    [Fact]
    public async Task Confirm_UnknownSession_IsNotFound()
    {
        var f = new Fixture { Stored = Good() };
        await Assert.ThrowsAsync<NotFoundException>(() => f.ConfirmAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Confirm_SessionOfAnotherListing_IsNotFound()
    {
        var f = new Fixture { Stored = Good() };
        var session = await f.StartAsync();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            f.Confirm().Handle(new ConfirmPropertyVideoCommand(Guid.NewGuid(), session.SessionId, f.UserId), default));
        Assert.Equal(PropertyVideoStatus.Pending, f.Repo.Rows[0].Status);
    }

    [Fact]
    public async Task Confirm_ReplacingAVideo_KeepsExactlyOne_AndDeletesTheOldFileAfterTheSave()
    {
        var f = new Fixture { Stored = Good() };
        var firstSession = await f.StartAsync();
        await f.ConfirmAsync(firstSession.SessionId);
        var oldPublicId = f.Repo.Rows.Single().PublicId;

        var secondSession = await f.StartAsync();
        var order = new List<string>();
        f.Uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).Callback(() => order.Add("save")).ReturnsAsync(1);
        f.Storage.Setup(s => s.DeleteVideoAsync(oldPublicId, It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("delete-old")).Returns(Task.CompletedTask);
        await f.ConfirmAsync(secondSession.SessionId);

        var row = Assert.Single(f.Repo.Rows);
        Assert.Equal(secondSession.SessionId, row.Id);
        Assert.Equal(PropertyVideoStatus.Ready, row.Status);
        Assert.Equal(["save", "delete-old"], order);
    }

    [Fact]
    public async Task Confirm_FailedReplacement_LeavesTheOldVideoUntouched()
    {
        var f = new Fixture { Stored = Good() };
        var firstSession = await f.StartAsync();
        await f.ConfirmAsync(firstSession.SessionId);
        var oldId = f.Repo.Rows.Single().Id;

        var secondSession = await f.StartAsync();
        f.Stored = Good() with { DurationSeconds = 400 };
        await Assert.ThrowsAsync<ValidationException>(() => f.ConfirmAsync(secondSession.SessionId));

        var row = Assert.Single(f.Repo.Rows);
        Assert.Equal(oldId, row.Id);
        Assert.Equal(PropertyVideoStatus.Ready, row.Status);
    }

    [Fact]
    public async Task Confirm_StoreCannotDeleteTheRejectedFile_StillRefusesTheVideo()
    {
        var f = new Fixture { Stored = Good() with { DurationSeconds = 400 }, DeleteFails = true };
        var session = await f.StartAsync();
        var ex = await Assert.ThrowsAsync<ValidationException>(() => f.ConfirmAsync(session.SessionId));
        Assert.Contains(PropertyVideoPolicy.TooLong, ex.ErrorCodes["Video"]);
    }

    [Fact]
    public async Task Delete_RemovesRowAndFile_AndIsIdempotent()
    {
        var f = new Fixture { Stored = Good() };
        var session = await f.StartAsync();
        await f.ConfirmAsync(session.SessionId);
        var publicId = f.Repo.Rows.Single().PublicId;

        await f.Delete().Handle(new DeletePropertyVideoCommand(f.PropertyId, f.UserId), default);
        await f.Delete().Handle(new DeletePropertyVideoCommand(f.PropertyId, f.UserId), default);

        Assert.Empty(f.Repo.Rows);
        Assert.Equal([publicId], f.Deleted);
    }

    [Fact]
    public async Task Delete_ByANonOwner_IsRefused_AndKeepsTheVideo()
    {
        var f = new Fixture { Stored = Good() };
        var session = await f.StartAsync();
        await f.ConfirmAsync(session.SessionId);
        f.Ownership.Setup(o => o.EnsureOwnerAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("not yours"));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            f.Delete().Handle(new DeletePropertyVideoCommand(f.PropertyId, f.UserId), default));
        Assert.Single(f.Repo.Rows);
        Assert.Empty(f.Deleted);
    }

    [Fact]
    public async Task Delete_WhenTheStoreFails_TheRowIsStillRemoved()
    {
        var f = new Fixture { Stored = Good() };
        var session = await f.StartAsync();
        await f.ConfirmAsync(session.SessionId);
        f.DeleteFails = true;

        await f.Delete().Handle(new DeletePropertyVideoCommand(f.PropertyId, f.UserId), default);

        Assert.Empty(f.Repo.Rows);
    }
}
