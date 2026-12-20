using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HudhudNestApi.Application.Auth.Abstractions;
using HudhudNestApi.Application.Auth.Commands.Login;
using HudhudNestApi.Application.Auth.Commands.ResendConfirmationEmail;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;

namespace HudhudNestApi.Auth.Tests.Application.Commands;

/// <summary>
/// QA phase 25 (P4-D11): an address nobody confirmed must not sign in, but only the person
/// who knows the password may learn that, and the confirmation link goes out again.
/// </summary>
[Trait("Category", "AuthCQRS")]
public sealed class UnconfirmedEmailLoginTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private static IdentityAccountSnapshot Account(bool emailConfirmed) =>
        new(
            IdentityId: UserId,
            UserAccountId: UserId,
            Email: "new@example.com",
            PhoneNumber: null,
            EmailConfirmed: emailConfirmed,
            PhoneConfirmed: false,
            HasPassword: true,
            IsDeleted: false,
            UserName: "new@example.com",
            SecurityStamp: "stamp");

    private static (LoginCommandHandler Handler, Mock<IAuthenticationSessionIssuer> Sessions, Mock<ISender> Sender)
        Build(bool emailConfirmed, LoginPasswordVerificationResult password)
    {
        var identity = new Mock<ILoginIdentityService>();
        identity
            .Setup(x => x.FindByEmailAsync("new@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Account(emailConfirmed));
        identity
            .Setup(x => x.IsLockedOutAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        identity
            .Setup(x => x.VerifyPasswordForSessionAsync(UserId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PasswordVerification(password, "stamp"));

        var sessions = new Mock<IAuthenticationSessionIssuer>();
        var sender = new Mock<ISender>();

        var handler = new LoginCommandHandler(
            identity.Object,
            sessions.Object,
            NullLogger<LoginCommandHandler>.Instance,
            Mock.Of<ISecurityAlertDispatcher>(),
            sender.Object);

        return (handler, sessions, sender);
    }

    [Fact]
    public async Task CorrectPassword_UnconfirmedEmail_IsRefused_ResendsTheLink_AndIssuesNoSession()
    {
        var (handler, sessions, sender) = Build(false, LoginPasswordVerificationResult.Success);

        var result = await handler.Handle(
            new LoginCommand("new@example.com", "Password123", "127.0.0.1", "de"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.EmailNotConfirmed);
        Assert.Empty(result.AccessToken);

        sessions.Verify(
            x => x.IssueAsync(It.IsAny<AuthenticationSessionRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);

        sender.Verify(
            x => x.Send(
                It.Is<ResendConfirmationEmailCommand>(c => c.Email == "new@example.com" && c.Language == "de"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task WrongPassword_UnconfirmedEmail_StaysAnOrdinaryInvalidCredentials()
    {
        var (handler, _, sender) = Build(false, LoginPasswordVerificationResult.InvalidPassword);

        var result = await handler.Handle(
            new LoginCommand("new@example.com", "wrong", "127.0.0.1"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.EmailNotConfirmed); // no oracle for strangers
        sender.Verify(
            x => x.Send(It.IsAny<ResendConfirmationEmailCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ResendFailure_DoesNotTurnTheRefusalIntoAServerError()
    {
        var (handler, _, sender) = Build(false, LoginPasswordVerificationResult.Success);
        sender
            .Setup(x => x.Send(It.IsAny<ResendConfirmationEmailCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("mail provider down"));

        var result = await handler.Handle(
            new LoginCommand("new@example.com", "Password123"),
            CancellationToken.None);

        Assert.True(result.EmailNotConfirmed);
    }
}
