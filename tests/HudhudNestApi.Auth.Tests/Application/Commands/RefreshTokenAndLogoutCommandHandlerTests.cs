using Microsoft.Extensions.Logging.Abstractions;
using HudhudNestApi.Application.Auth.Commands.Logout;
using HudhudNestApi.Application.Auth.Commands.RefreshToken;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Auth.Tests.Application.Commands;

[Trait("Category", "AuthCQRS")]
public sealed class RefreshTokenCommandHandlerTests
{
    private const string ExistingRefreshToken =
        "existing-refresh-token";

    private const string NewRefreshToken =
        "new-refresh-token";

    private const string IpAddress =
        "203.0.113.10";

    [Fact(
        DisplayName =
            "RefreshToken rotates an active token and issues a new access token")]
    public async Task
        ActiveToken_RotatesRefreshToken_AndIssuesAccessToken()
    {
        var userId =
            Guid.NewGuid();

        var tokenId =
            Guid.NewGuid();

        var stored =
            new RefreshTokenRecord(
                tokenId,
                userId,
                DateTime.UtcNow.AddHours(1),
                IsRevoked: false);

        var identity =
            CreateIdentitySnapshot(userId);

        var refreshTokens =
            CreateTransactionalRefreshTokenRepository();

        refreshTokens
            .Setup(x => x.GetByRefreshTokenAsync(
                ExistingRefreshToken,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored);

        refreshTokens
            .Setup(x => x.RevokeIfActiveAsync(
                tokenId,
                It.IsAny<DateTime>(),
                IpAddress,
                NewRefreshToken,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        refreshTokens
            .Setup(x => x.AddRotatedAsync(
                It.IsAny<RefreshTokenRecord>(),
                NewRefreshToken,
                IpAddress,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var identityService =
            new Mock<IRefreshTokenIdentityService>();

        identityService
            .Setup(x => x.FindByIdAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(identity);

        identityService
            .Setup(x => x.GetRolesAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { RoleNames.User });

        var tokenService =
            new Mock<ITokenService>();

        tokenService
            .Setup(x => x.GenerateRefreshToken())
            .Returns(NewRefreshToken);

        tokenService
            .Setup(x => x.GenerateAccessToken(
                It.Is<AccessTokenSubject>(
                    subject =>
                        subject.IdentityId == userId &&
                        subject.Email == identity.Email &&
                        subject.UserName == identity.UserName &&
                        subject.SecurityStamp == identity.SecurityStamp),
                It.Is<IReadOnlyCollection<string>>(
                    roles => roles.Contains(RoleNames.User))))
            .Returns("new-access-token");

        var jwtSettings =
            new Mock<IJwtTokenSettings>();

        jwtSettings
            .SetupGet(x => x.AccessTokenMinutes)
            .Returns(30);

        var cacheInvalidator =
            new Mock<IUserSecurityStampCacheInvalidator>();

        var auditLogs =
            new Mock<IAuditLogService>();

        var handler =
            new RefreshTokenCommandHandler(
                refreshTokens.Object,
                identityService.Object,
                tokenService.Object,
                jwtSettings.Object,
                CreateReuseHandler(
                    refreshTokens,
                    identityService,
                    cacheInvalidator,
                    auditLogs),
                NullLogger<RefreshTokenCommandHandler>.Instance);

        var result =
            await handler.Handle(
                new RefreshTokenCommand(
                    ExistingRefreshToken,
                    IpAddress),
                CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("new-access-token", result.AccessToken);
        Assert.Equal(NewRefreshToken, result.RefreshToken);
        Assert.Equal(1800, result.ExpiresIn);

        refreshTokens.Verify(x => x.RevokeIfActiveAsync(
            tokenId,
            It.IsAny<DateTime>(),
            IpAddress,
            NewRefreshToken,
            It.IsAny<CancellationToken>()),
            Times.Once);

        refreshTokens.Verify(x => x.AddRotatedAsync(
                It.IsAny<RefreshTokenRecord>(),
            NewRefreshToken,
            IpAddress,
            It.IsAny<CancellationToken>()),
            Times.Once);

        refreshTokens.Verify(x => x.RevokeActiveTokensForUserAsync(
            It.IsAny<Guid>(),
            It.IsAny<DateTime>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()),
            Times.Never);

        cacheInvalidator.Verify(x => x.InvalidateAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()),
            Times.Never);

        auditLogs.Verify(x => x.LogAsync(
            It.IsAny<Guid?>(),
            It.IsAny<string>(),
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(
        DisplayName =
            "RefreshToken detects reuse of a revoked token and revokes all active sessions")]
    public async Task
        RevokedToken_RevokesActiveSessions_UpdatesStamp_InvalidatesCache_AndAuditsReuse()
    {
        var userId =
            Guid.NewGuid();

        // A token that was ROTATED away (it names its successor) and is presented again is the theft signal.
        var stored =
            new RefreshTokenRecord(
                Guid.NewGuid(),
                userId,
                DateTime.UtcNow.AddHours(1),
                IsRevoked: true,
                RevokedAt: DateTime.UtcNow.AddHours(-1),
                ReplacedByTokenHash: "successor-hash");

        var refreshTokens =
            CreateTransactionalRefreshTokenRepository();

        refreshTokens
            .Setup(x => x.GetByRefreshTokenAsync(
                ExistingRefreshToken,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored);

        refreshTokens
            .Setup(x => x.RevokeActiveTokensForUserAsync(
                userId,
                It.IsAny<DateTime>(),
                IpAddress,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var identityService =
            CreateIdentityServiceForReuseHandling(userId);

        var cacheInvalidator =
            new Mock<IUserSecurityStampCacheInvalidator>();

        cacheInvalidator
            .Setup(x => x.InvalidateAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var auditLogs =
            CreateAuditLogService();

        var tokenService =
            new Mock<ITokenService>();

        var handler =
            CreateRefreshHandler(
                refreshTokens,
                identityService,
                tokenService,
                cacheInvalidator,
                auditLogs);

        var result =
            await handler.Handle(
                new RefreshTokenCommand(
                    ExistingRefreshToken,
                    IpAddress),
                CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(
            "Refresh token reuse detected. All active sessions were revoked.",
            result.Message);
        Assert.Equal(
            RefreshTokenErrorCodes.ReuseDetected,
            result.ErrorCode);

        VerifyReuseHandling(
            refreshTokens,
            identityService,
            cacheInvalidator,
            auditLogs,
            userId);

        refreshTokens.Verify(x => x.RevokeIfActiveAsync(
            It.IsAny<Guid>(),
            It.IsAny<DateTime>(),
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()),
            Times.Never);

        tokenService.Verify(x => x.GenerateRefreshToken(), Times.Never);
        tokenService.Verify(x => x.GenerateAccessToken(
            It.IsAny<AccessTokenSubject>(),
            It.IsAny<IReadOnlyCollection<string>>()),
            Times.Never);
    }

    [Fact(
        DisplayName =
            "RefreshToken treats failed active-token revocation as a concurrent rotation")]
    public async Task
        RevokeIfActiveReturnsFalse_DoesNotRevokeTheWinningConcurrentSession()
    {
        var userId =
            Guid.NewGuid();

        var tokenId =
            Guid.NewGuid();

        var stored =
            new RefreshTokenRecord(
                tokenId,
                userId,
                DateTime.UtcNow.AddHours(1),
                IsRevoked: false);

        var refreshTokens =
            CreateTransactionalRefreshTokenRepository();

        refreshTokens
            .Setup(x => x.GetByRefreshTokenAsync(
                ExistingRefreshToken,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored);

        refreshTokens
            .Setup(x => x.RevokeIfActiveAsync(
                tokenId,
                It.IsAny<DateTime>(),
                IpAddress,
                NewRefreshToken,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        refreshTokens
            .Setup(x => x.RevokeActiveTokensForUserAsync(
                userId,
                It.IsAny<DateTime>(),
                IpAddress,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var identityService =
            CreateIdentityServiceForReuseHandling(userId);

        var cacheInvalidator =
            new Mock<IUserSecurityStampCacheInvalidator>();

        cacheInvalidator
            .Setup(x => x.InvalidateAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var auditLogs =
            CreateAuditLogService();

        var tokenService =
            new Mock<ITokenService>();

        tokenService
            .Setup(x => x.GenerateRefreshToken())
            .Returns(NewRefreshToken);

        var handler =
            CreateRefreshHandler(
                refreshTokens,
                identityService,
                tokenService,
                cacheInvalidator,
                auditLogs);

        var result =
            await handler.Handle(
                new RefreshTokenCommand(
                    ExistingRefreshToken,
                    IpAddress),
                CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(
            "Refresh token was already rotated by another request.",
            result.Message);
        Assert.Equal(
            RefreshTokenErrorCodes.RotationConflict,
            result.ErrorCode);

        refreshTokens.Verify(x => x.RevokeActiveTokensForUserAsync(
            It.IsAny<Guid>(),
            It.IsAny<DateTime>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Never);
        cacheInvalidator.Verify(x => x.InvalidateAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()), Times.Never);
        auditLogs.Verify(x => x.LogAsync(
            It.IsAny<Guid?>(),
            It.IsAny<string>(),
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Never);

        refreshTokens.Verify(x => x.AddAsync(
            It.IsAny<Guid>(),
            It.IsAny<string>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()),
            Times.Never);

        tokenService.Verify(x => x.GenerateAccessToken(
            It.IsAny<AccessTokenSubject>(),
            It.IsAny<IReadOnlyCollection<string>>()),
            Times.Never);
    }

    [Fact(
        DisplayName =
            "RefreshToken reports REFRESH_TOKEN_EXPIRED when the token hash is unknown")]
    public async Task
        UnknownToken_ReturnsExpiredErrorCode()
    {
        var refreshTokens =
            CreateTransactionalRefreshTokenRepository();

        refreshTokens
            .Setup(x => x.GetByRefreshTokenAsync(
                ExistingRefreshToken,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((RefreshTokenRecord?)null);

        var identityService =
            new Mock<IRefreshTokenIdentityService>();

        var cacheInvalidator =
            new Mock<IUserSecurityStampCacheInvalidator>();

        var auditLogs =
            CreateAuditLogService();

        var tokenService =
            new Mock<ITokenService>();

        var handler =
            CreateRefreshHandler(
                refreshTokens,
                identityService,
                tokenService,
                cacheInvalidator,
                auditLogs);

        var result =
            await handler.Handle(
                new RefreshTokenCommand(
                    ExistingRefreshToken,
                    IpAddress),
                CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(
            RefreshTokenErrorCodes.Expired,
            result.ErrorCode);
    }

    private static RefreshTokenCommandHandler CreateRefreshHandler(
        Mock<IRefreshTokenRepository> refreshTokens,
        Mock<IRefreshTokenIdentityService> identityService,
        Mock<ITokenService> tokenService,
        Mock<IUserSecurityStampCacheInvalidator> cacheInvalidator,
        Mock<IAuditLogService> auditLogs)
    {
        var jwtSettings =
            new Mock<IJwtTokenSettings>();

        jwtSettings
            .SetupGet(x => x.AccessTokenMinutes)
            .Returns(30);

        return new RefreshTokenCommandHandler(
            refreshTokens.Object,
            identityService.Object,
            tokenService.Object,
            jwtSettings.Object,
            CreateReuseHandler(
                refreshTokens,
                identityService,
                cacheInvalidator,
                auditLogs),
            NullLogger<RefreshTokenCommandHandler>.Instance);
    }

    private static RefreshTokenReuseHandler CreateReuseHandler(
        Mock<IRefreshTokenRepository> refreshTokens,
        Mock<IRefreshTokenIdentityService> identityService,
        Mock<IUserSecurityStampCacheInvalidator> cacheInvalidator,
        Mock<IAuditLogService> auditLogs)
        => new(
            refreshTokens.Object,
            identityService.Object,
            cacheInvalidator.Object,
            auditLogs.Object,
            NullLogger<RefreshTokenReuseHandler>.Instance);

    private static Mock<IRefreshTokenRepository>
        CreateTransactionalRefreshTokenRepository()
    {
        var refreshTokens =
            new Mock<IRefreshTokenRepository>();

        refreshTokens
            .Setup(x => x.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<RefreshTokenResult>>>(),
                It.IsAny<CancellationToken>()))
            .Returns(
                (Func<CancellationToken, Task<RefreshTokenResult>> action,
                    CancellationToken ct) =>
                    action(ct));

        return refreshTokens;
    }

    private static Mock<IRefreshTokenIdentityService>
        CreateIdentityServiceForReuseHandling(
            Guid userId)
    {
        var identityService =
            new Mock<IRefreshTokenIdentityService>();

        identityService
            .Setup(x => x.FindByIdAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                CreateIdentitySnapshot(userId));

        identityService
            .Setup(x => x.UpdateSecurityStampAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                IdentityOperationResult.Success());

        return identityService;
    }

    private static Mock<IAuditLogService> CreateAuditLogService()
    {
        var auditLogs =
            new Mock<IAuditLogService>();

        auditLogs
            .Setup(x => x.LogAsync(
                It.IsAny<Guid?>(),
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        return auditLogs;
    }

    private static void VerifyReuseHandling(
        Mock<IRefreshTokenRepository> refreshTokens,
        Mock<IRefreshTokenIdentityService> identityService,
        Mock<IUserSecurityStampCacheInvalidator> cacheInvalidator,
        Mock<IAuditLogService> auditLogs,
        Guid userId)
    {
        refreshTokens.Verify(x => x.RevokeActiveTokensForUserAsync(
            userId,
            It.IsAny<DateTime>(),
            IpAddress,
            It.IsAny<CancellationToken>()),
            Times.Once);

        identityService.Verify(x => x.UpdateSecurityStampAsync(
            userId,
            It.IsAny<CancellationToken>()),
            Times.Once);

        cacheInvalidator.Verify(x => x.InvalidateAsync(
            userId,
            It.IsAny<CancellationToken>()),
            Times.Once);

        auditLogs.Verify(x => x.LogAsync(
            userId,
            AuditActions.RefreshTokenReuseDetected,
            IpAddress,
            It.IsAny<string?>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static IdentityAccountSnapshot CreateIdentitySnapshot(
        Guid userId)
        => new(
            IdentityId: userId,
            UserAccountId: userId,
            Email: "naeem@example.com",
            PhoneNumber: "+963944000000",
            EmailConfirmed: true,
            PhoneConfirmed: true,
            HasPassword: true,
            IsDeleted: false,
            UserName: "naeem@example.com",
            SecurityStamp: $"stamp-{userId:N}");
}

[Trait("Category", "AuthCQRS")]
public sealed class LogoutCommandHandlerTests
{
    [Fact(
        DisplayName =
            "Logout with only a live refresh token (expired access token) still revokes it and ends the user's access tokens")]
    public async Task NoUserId_LiveRefreshToken_ResolvesTheOwner_AndRevokesIt()
    {
        var userId =
            Guid.NewGuid();

        var refreshTokens =
            new Mock<IRefreshTokenRepository>();

        refreshTokens
            .Setup(x => x.GetByRefreshTokenAsync(
                "refresh-token",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RefreshTokenRecord(
                Guid.NewGuid(),
                userId,
                DateTime.UtcNow.AddDays(1),
                IsRevoked: false));

        refreshTokens
            .Setup(x => x.RevokeSessionAsync((Guid?)null,
                "refresh-token",
                It.IsAny<DateTime>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionRevocationResult(Found: true, UserId: userId, RevokedCount: 1));

        var identityService =
            new Mock<ILogoutIdentityService>();

        identityService
            .Setup(x => x.FindByIdAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdentityAccountSnapshot(
                IdentityId: userId,
                UserAccountId: userId,
                Email: "naeem@example.com",
                PhoneNumber: null,
                EmailConfirmed: true,
                PhoneConfirmed: false,
                HasPassword: true,
                IsDeleted: false,
                UserName: "naeem@example.com",
                SecurityStamp: "stamp"));

        identityService
            .Setup(x => x.UpdateSecurityStampAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdentityOperationResult.Success());

        var cacheInvalidator =
            new Mock<IUserSecurityStampCacheInvalidator>();

        var handler =
            new LogoutCommandHandler(
                refreshTokens.Object,
                identityService.Object,
                cacheInvalidator.Object,
                Mock.Of<IDeviceTokenService>(),
                NullLogger<LogoutCommandHandler>.Instance);

        await handler.Handle(
            new LogoutCommand(
                UserId: null,
                RefreshToken: "refresh-token",
                IpAddress: "198.51.100.20"),
            CancellationToken.None);

        refreshTokens.Verify(x => x.RevokeSessionAsync(
            (Guid?)null, // no Bearer: asked without an expected owner; the repository reports whose session it ended
            "refresh-token",
            It.IsAny<DateTime>(),
            "198.51.100.20",
            It.IsAny<CancellationToken>()),
            Times.Once);

        identityService.Verify(x => x.UpdateSecurityStampAsync(
            userId,
            It.IsAny<CancellationToken>()),
            Times.Once);

        cacheInvalidator.Verify(x => x.InvalidateAsync(
            userId,
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory(
        DisplayName =
            "Logout without a user id does nothing for an unknown, revoked or expired refresh token")]
    [InlineData("unknown")]
    [InlineData("revoked")]
    [InlineData("expired")]
    public async Task NoUserId_DeadRefreshToken_ChangesNothing(string kind)
    {
        var refreshTokens =
            new Mock<IRefreshTokenRepository>();

        RefreshTokenRecord? stored = kind switch
        {
            "revoked" => new RefreshTokenRecord(
                Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow.AddDays(1), IsRevoked: true),
            "expired" => new RefreshTokenRecord(
                Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow.AddMinutes(-1), IsRevoked: false),
            _ => null
        };

        // What the repository answers for such a token: nothing live was ended ('unknown' is not even found).
        refreshTokens
            .Setup(x => x.RevokeSessionAsync(
                It.IsAny<Guid?>(),
                "refresh-token",
                It.IsAny<DateTime>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored is null
                ? new SessionRevocationResult(Found: false, UserId: null, RevokedCount: 0)
                : new SessionRevocationResult(Found: true, UserId: stored.UserId, RevokedCount: 0));

        var identityService =
            new Mock<ILogoutIdentityService>();

        var cacheInvalidator =
            new Mock<IUserSecurityStampCacheInvalidator>();

        var handler =
            new LogoutCommandHandler(
                refreshTokens.Object,
                identityService.Object,
                cacheInvalidator.Object,
                Mock.Of<IDeviceTokenService>(),
                NullLogger<LogoutCommandHandler>.Instance);

        await handler.Handle(
            new LogoutCommand(
                UserId: null,
                RefreshToken: "refresh-token"),
            CancellationToken.None);

        // The sign-out is delegated to the repository (it decides under the session lock); a dead or unknown token
        // changes nothing around it: no stamp, no cache, no device.
        refreshTokens.Verify(x => x.RevokeSessionAsync(
            null,
            "refresh-token",
            It.IsAny<DateTime>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()),
            Times.Once);

        identityService.Verify(x => x.UpdateSecurityStampAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()),
            Times.Never);

        cacheInvalidator.Verify(x => x.InvalidateAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(
        DisplayName =
            "Logout invalidates security-stamp cache even when the identity cannot be resolved")]
    public async Task
        MissingIdentity_InvalidatesSecurityStampCache_WithoutUpdatingIdentityStamp()
    {
        var userId =
            Guid.NewGuid();

        var refreshTokens =
            new Mock<IRefreshTokenRepository>();

        refreshTokens
            .Setup(x => x.RevokeSessionAsync(userId,
                "refresh-token",
                It.IsAny<DateTime>(),
                "198.51.100.20",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionRevocationResult(Found: false, UserId: null, RevokedCount: 0));

        var identityService =
            new Mock<ILogoutIdentityService>();

        identityService
            .Setup(x => x.FindByIdAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityAccountSnapshot?)null);

        var cacheInvalidator =
            new Mock<IUserSecurityStampCacheInvalidator>();

        cacheInvalidator
            .Setup(x => x.InvalidateAsync(
                userId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler =
            new LogoutCommandHandler(
                refreshTokens.Object,
                identityService.Object,
                cacheInvalidator.Object,
                Mock.Of<IDeviceTokenService>(),
                NullLogger<LogoutCommandHandler>.Instance);

        await handler.Handle(
            new LogoutCommand(
                userId,
                "refresh-token",
                "198.51.100.20"),
            CancellationToken.None);

        refreshTokens.Verify(x => x.RevokeSessionAsync(
            userId,
            "refresh-token",
            It.IsAny<DateTime>(),
            "198.51.100.20",
            It.IsAny<CancellationToken>()),
            Times.Once);

        identityService.Verify(x => x.UpdateSecurityStampAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()),
            Times.Never);

        cacheInvalidator.Verify(x => x.InvalidateAsync(
            userId,
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static (LogoutCommandHandler Handler, Mock<IDeviceTokenService> Devices, Mock<IRefreshTokenRepository> Tokens)
        BuildHandlerForUser(Guid userId, Action<Mock<IDeviceTokenService>>? configureDevices = null)
    {
        var refreshTokens = new Mock<IRefreshTokenRepository>();
        refreshTokens
            .Setup(x => x.RevokeSessionAsync(userId, "refresh-token", It.IsAny<DateTime>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionRevocationResult(Found: true, UserId: userId, RevokedCount: 1));

        var identityService = new Mock<ILogoutIdentityService>();
        identityService
            .Setup(x => x.FindByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityAccountSnapshot?)null);

        var devices = new Mock<IDeviceTokenService>();
        configureDevices?.Invoke(devices);

        var handler = new LogoutCommandHandler(
            refreshTokens.Object,
            identityService.Object,
            Mock.Of<IUserSecurityStampCacheInvalidator>(),
            devices.Object,
            NullLogger<LogoutCommandHandler>.Instance);

        return (handler, devices, refreshTokens);
    }

    [Fact(DisplayName = "Logout with a push token unbinds only that token for the signing-out user")]
    public async Task Logout_WithPushToken_UnbindsThatDeviceForThatUser()
    {
        var userId = Guid.NewGuid();
        var (handler, devices, tokens) = BuildHandlerForUser(userId);

        await handler.Handle(new LogoutCommand(userId, "refresh-token", null, "fcm-device-1"), CancellationToken.None);

        devices.Verify(x => x.UnregisterAsync(userId, "fcm-device-1", It.IsAny<CancellationToken>()), Times.Once);
        devices.Verify(x => x.RemoveAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        tokens.Verify(x => x.RevokeSessionAsync(userId, "refresh-token", It.IsAny<DateTime>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "Logout without a push token touches no device row")]
    public async Task Logout_WithoutPushToken_UnbindsNothing()
    {
        var userId = Guid.NewGuid();
        var (handler, devices, _) = BuildHandlerForUser(userId);

        await handler.Handle(new LogoutCommand(userId, "refresh-token"), CancellationToken.None);

        devices.Verify(x => x.UnregisterAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "Logout still ends the session when unbinding the device fails")]
    public async Task Logout_UnbindFails_SessionStillEnded()
    {
        var userId = Guid.NewGuid();
        var (handler, _, tokens) = BuildHandlerForUser(userId, devices =>
            devices
                .Setup(x => x.UnregisterAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("database unavailable")));

        await handler.Handle(new LogoutCommand(userId, "refresh-token", null, "fcm-device-1"), CancellationToken.None);

        tokens.Verify(x => x.RevokeSessionAsync(userId, "refresh-token", It.IsAny<DateTime>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "A repeated logout is safe and unbinds idempotently")]
    public async Task Logout_Twice_IsSafe()
    {
        var userId = Guid.NewGuid();
        var (handler, devices, _) = BuildHandlerForUser(userId);
        var command = new LogoutCommand(userId, "refresh-token", null, "fcm-device-1");

        await handler.Handle(command, CancellationToken.None);
        await handler.Handle(command, CancellationToken.None);

        devices.Verify(x => x.UnregisterAsync(userId, "fcm-device-1", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact(DisplayName = "A sign-out that could not get the session lock in time throws SessionLockTimeoutException and changes nothing around it (no device unbind, no stamp, no cache)")]
    public async Task LockTimeout_Throws_AndDoesNothingElse()
    {
        var userId = Guid.NewGuid();
        var refreshTokens = new Mock<IRefreshTokenRepository>();
        refreshTokens
            .Setup(x => x.RevokeSessionAsync(userId, "refresh-token", It.IsAny<DateTime>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionRevocationResult(Found: true, UserId: userId, RevokedCount: 0, LockTimedOut: true));
        var identity = new Mock<ILogoutIdentityService>();
        var cache = new Mock<IUserSecurityStampCacheInvalidator>();
        var devices = new Mock<IDeviceTokenService>();
        var handler = new LogoutCommandHandler(refreshTokens.Object, identity.Object, cache.Object, devices.Object, NullLogger<LogoutCommandHandler>.Instance);

        await Assert.ThrowsAsync<SessionLockTimeoutException>(() =>
            handler.Handle(new LogoutCommand(userId, "refresh-token", null, "fcm-device-1"), CancellationToken.None));

        devices.Verify(x => x.UnregisterAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        identity.Verify(x => x.UpdateSecurityStampAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        cache.Verify(x => x.InvalidateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "An anonymous logout with a dead refresh token unbinds no device")]
    public async Task AnonymousLogout_DeadToken_UnbindsNothing()
    {
        var refreshTokens = new Mock<IRefreshTokenRepository>();
        refreshTokens
            .Setup(x => x.RevokeSessionAsync(It.IsAny<Guid?>(), "refresh-token", It.IsAny<DateTime>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionRevocationResult(Found: true, UserId: Guid.NewGuid(), RevokedCount: 0));
        var devices = new Mock<IDeviceTokenService>();
        var handler = new LogoutCommandHandler(
            refreshTokens.Object,
            Mock.Of<ILogoutIdentityService>(),
            Mock.Of<IUserSecurityStampCacheInvalidator>(),
            devices.Object,
            NullLogger<LogoutCommandHandler>.Instance);

        await handler.Handle(new LogoutCommand(null, "refresh-token", null, "fcm-device-1"), CancellationToken.None);

        devices.Verify(x => x.UnregisterAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
