using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Auth.Abstractions;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Commands.ResendConfirmationEmail;
using HudhudNestApi.Application.Auth.Models;

namespace HudhudNestApi.Application.Auth.Commands.Login;

public sealed record LoginCommand(
    string Email,
    string Password,
    string? IpAddress = null,
    string? Language = null) : IRequest<LoginResult>;

public sealed record LoginResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public string AccessToken { get; init; } = string.Empty;
    public string RefreshToken { get; init; } = string.Empty;
    public int ExpiresIn { get; init; }

    /// <summary>
    /// True when the password was right but the address was never confirmed. Only ever set
    /// after a correct password, so it cannot be used to discover which addresses exist.
    /// </summary>
    public bool EmailNotConfirmed { get; init; }

    public static LoginResult Ok(
        string accessToken,
        string refreshToken,
        int expiresIn) =>
        new()
        {
            Success = true,
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresIn = expiresIn
        };

    public static LoginResult InvalidCredentials() =>
        new() { Message = "Invalid credentials." };

    public static LoginResult NotConfirmed() =>
        new() { Message = "Email address is not confirmed.", EmailNotConfirmed = true };
}

public sealed class LoginCommandHandler : IRequestHandler<LoginCommand, LoginResult>
{
    private readonly ILoginIdentityService _identity;
    private readonly IAuthenticationSessionIssuer _sessions;
    private readonly ILogger<LoginCommandHandler> _logger;
    private readonly ISecurityAlertDispatcher _securityAlerts;
    private readonly ISender _sender;

    // Takes the dispatcher, not ISecurityAlertService. Sending an email from here meant
    // either awaiting SMTP inside the login request or discarding the task and racing
    // scope disposal; the queue removes that choice.
    public LoginCommandHandler(
        ILoginIdentityService identity,
        IAuthenticationSessionIssuer sessions,
        ILogger<LoginCommandHandler> logger,
        ISecurityAlertDispatcher securityAlerts,
        ISender sender)
    {
        _identity = identity;
        _sessions = sessions;
        _logger = logger;
        _securityAlerts = securityAlerts;
        _sender = sender;
    }

    public async Task<LoginResult> Handle(
        LoginCommand request,
        CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var identity = await _identity.FindByEmailAsync(email, cancellationToken);
        if (identity is null || identity.IsDeleted)
        {
            // Spend the same hashing time a real verification would, so "no such
            // account" cannot be told from "wrong password" by response time alone.
            // Returning here without hashing was a free user-enumeration oracle.
            await _identity.VerifyDummyPasswordAsync(cancellationToken);

            _logger.LogWarning("Login failed: no active account for the submitted address.");
            return LoginResult.InvalidCredentials();
        }

        // Check if account is locked due to too many failed attempts
        if (await _identity.IsLockedOutAsync(identity.IdentityId, cancellationToken))
        {
            var lockoutEnd = await _identity.GetLockoutEndAsync(identity.IdentityId, cancellationToken);
            var failedCount = await _identity.GetAccessFailedCountAsync(identity.IdentityId, cancellationToken);
            _logger.LogWarning(
                "Account is locked. UserId: {UserId}, FailedAttempts: {FailedCount}, LockoutUntil: {LockoutEnd}",
                identity.IdentityId,
                failedCount,
                lockoutEnd);

            // A locked account also returned before hashing anything, which made it the
            // fastest of the three outcomes and therefore identifiable on its own.
            await _identity.VerifyDummyPasswordAsync(cancellationToken);

            // Hand the alert to the background dispatcher. This used to be
            // `_ = SendAccountLockedAlertAsync(...)`, a discarded task holding a scoped
            // ISecurityAlertService and its DbContext past the end of the request scope.
            QueueAccountLockedAlert(
                identity,
                lockoutEnd?.DateTime,
                request.IpAddress);

            return LoginResult.InvalidCredentials();
        }

        // Verify password with lockout tracking
        // Also returns the credential version of the row whose hash was checked: the sign-in below is issued only if the
        // account still has that hash when the session is stored (a password change that lands in between wins).
        var verification = await _identity.VerifyPasswordForSessionAsync(
            identity.IdentityId,
            request.Password,
            cancellationToken);
        var passwordVerificationResult = verification.Result;

        if (passwordVerificationResult != LoginPasswordVerificationResult.Success)
        {
            var failedCount = await _identity.GetAccessFailedCountAsync(identity.IdentityId, cancellationToken);
            _logger.LogWarning(
                "Password authentication failed. UserId: {UserId}, FailedAttempts: {FailedCount}, Result: {VerificationResult}",
                identity.IdentityId,
                failedCount,
                passwordVerificationResult);

            // Same change as the lockout path: queue rather than discard a running task.
            QueueFailedLoginAlert(
                identity,
                failedCount,
                request.IpAddress);

            return LoginResult.InvalidCredentials();
        }

        // QA phase 25 (P4-D11): a correct password on an address nobody confirmed no longer
        // signs in. Signing in unconfirmed let anyone hold an address that is not theirs
        // (and publish and contact from it), and let a social-login attacker pre-register
        // the victim's address. This is checked only AFTER the password matched, so the
        // answer never tells a stranger whether an address has an account. The confirmation
        // link goes out again here (the existing 3-per-24h limiter still applies and is
        // swallowed by that handler), so the person is one tap from the way forward.
        if (!identity.EmailConfirmed && !string.IsNullOrWhiteSpace(identity.Email))
        {
            try
            {
                await _sender.Send(
                    new ResendConfirmationEmailCommand(identity.Email, request.Language),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Confirmation link could not be re-sent at login for identity {IdentityId}.",
                    identity.IdentityId);
            }

            return LoginResult.NotConfirmed();
        }

        var session = await _sessions.IssueAsync(
            new AuthenticationSessionRequest(
                identity,
                "password",
                request.IpAddress,
                SuccessfulLoginRecordingMode.BestEffort,
                verification.SecurityStamp,
                verification.CredentialVersion),
            cancellationToken);
        return session.Succeeded
            ? LoginResult.Ok(
                session.AccessToken!,
                session.RefreshToken!,
                session.ExpiresInSeconds)
            : LoginResult.InvalidCredentials();
    }

    /// <summary>
    /// Queues the "your account is locked" alert, when there is an address to send it to.
    /// </summary>
    private void QueueAccountLockedAlert(
        IdentityAccountSnapshot user,
        DateTime? lockoutEnd,
        string? ipAddress)
    {
        // Phone-only accounts exist and have nowhere to deliver an email alert.
        if (string.IsNullOrWhiteSpace(user.Email) ||
            string.IsNullOrWhiteSpace(user.UserName))
        {
            return;
        }

        _securityAlerts.Enqueue(new SecurityAlertRequest(
            SecurityAlertKind.AccountLocked,
            UserEmail: user.Email,
            UserName: user.UserName,
            IpAddress: ipAddress,
            LockoutEnd: lockoutEnd));
    }

    /// <summary>
    /// Queues the appropriate security alert based on failed attempt count.
    /// Alert levels:
    /// - 3 attempts: Warning email
    /// - 4 attempts: Critical warning with password change request
    /// </summary>
    private void QueueFailedLoginAlert(
        IdentityAccountSnapshot user,
        int failedAttemptCount,
        string? ipAddress)
    {
        if (failedAttemptCount is not (3 or 4) ||
            string.IsNullOrWhiteSpace(user.Email) ||
            string.IsNullOrWhiteSpace(user.UserName))
        {
            return;
        }

        _securityAlerts.Enqueue(new SecurityAlertRequest(
            SecurityAlertKind.FailedLoginAttempt,
            UserEmail: user.Email,
            UserName: user.UserName,
            IpAddress: ipAddress,
            FailedAttemptCount: failedAttemptCount,
            AttemptTimeUtc: DateTime.UtcNow));
    }
}

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(320).EmailAddress();
        RuleFor(x => x.Password).NotEmpty();
    }
}
