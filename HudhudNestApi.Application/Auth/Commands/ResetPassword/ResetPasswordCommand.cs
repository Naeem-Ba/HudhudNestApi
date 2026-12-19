using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;

namespace HudhudNestApi.Application.Auth.Commands.ResetPassword;

public sealed record ResetPasswordCommand(
    string Email,
    string Token,
    string NewPassword,
    string ConfirmPassword,
    string? IpAddress = null)
    : IRequest<ResetPasswordResult>;

public sealed record ResetPasswordResult
{
    public bool Success { get; init; }

    public bool Conflict { get; init; }

    public string Message { get; init; } =
        string.Empty;

    public IReadOnlyList<string> Errors { get; init; } =
        Array.Empty<string>();

    /// <summary>Stable code per entry of <see cref="Errors"/> (see IdentityOperationResult.ErrorCodes).</summary>
    public IReadOnlyList<string> ErrorCodes { get; init; } =
        Array.Empty<string>();

    public static ResetPasswordResult Ok()
        => new()
        {
            Success = true,
            Message =
                "Password has been reset successfully."
        };

    public static ResetPasswordResult BadRequest(
        string message)
        => new()
        {
            Success = false,
            Message = message
        };

    public static ResetPasswordResult ConflictResult(
        string message)
        => new()
        {
            Success = false,
            Conflict = true,
            Message = message
        };

    public static ResetPasswordResult Fail(
        IEnumerable<string> errors,
        IEnumerable<string>? errorCodes = null)
        => new()
        {
            Success = false,
            Errors = errors.ToArray(),
            ErrorCodes = errorCodes?.ToArray() ?? Array.Empty<string>()
        };
}

public sealed class ResetPasswordCommandHandler
    : IRequestHandler<
        ResetPasswordCommand,
        ResetPasswordResult>
{
    // Same text Identity reports for a rejected token, so the unknown-address answer matches it.
    private const string InvalidTokenError = "Invalid token.";

    // ... and the code Identity gives it, so the two bodies stay byte-identical.
    private const string InvalidTokenCode = "InvalidToken";

    private readonly IResetPasswordIdentityService _identity;

    private readonly IRefreshTokenRepository _refreshTokens;

    private readonly ILogger<ResetPasswordCommandHandler>
        _logger;

    public ResetPasswordCommandHandler(
        IResetPasswordIdentityService identity,
        IRefreshTokenRepository refreshTokens,
        ILogger<ResetPasswordCommandHandler> logger)
    {
        _identity = identity;
        _refreshTokens = refreshTokens;
        _logger = logger;
    }

    public async Task<ResetPasswordResult> Handle(
        ResetPasswordCommand request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(
                request.Email) ||
            string.IsNullOrWhiteSpace(
                request.Token) ||
            string.IsNullOrWhiteSpace(
                request.NewPassword))
        {
            return ResetPasswordResult.BadRequest(
                "Email, token, and new password are required.");
        }

        if (!string.Equals(
                request.NewPassword,
                request.ConfirmPassword,
                StringComparison.Ordinal))
        {
            return ResetPasswordResult.BadRequest(
                "New password and confirmation password do not match.");
        }

        var email =
            NormalizeEmail(request.Email);

        var identity =
            await _identity.FindByEmailAsync(
                email,
                ct);

        // An unknown or deleted address answers exactly like a known address with a bad token
        // (same status, same body), so this endpoint cannot be used to list registered emails.
        if (identity is null ||
            identity.IsDeleted)
        {
            return ResetPasswordResult.Fail(
                new[] { InvalidTokenError },
                new[] { InvalidTokenCode });
        }

        // Deliberately no "new password equals the current one" check here: it ran before the
        // token was validated, so anyone who knew an address could probe the current password
        // with a made-up token (409 = match) without ever touching the account lockout counter.

        var token =
            Uri.UnescapeDataString(
                request.Token);

        var changedAtUtc =
            DateTime.UtcNow;

        // One transaction, lock first (see ChangePasswordCommandHandler): the new password, the credential-change
        // timestamp and the end of every earlier refresh token are committed together, or the reset is rolled back
        // and the caller gets SessionLockTimeoutException (503) with the reset token still unused. Database work only
        // inside; the stamp cache follows after the commit.
        var reset =
            await _refreshTokens
                .ExecuteCredentialChangeAsync(
                    identity.IdentityId,
                    async innerCt =>
                    {
                        var resetResult =
                            await _identity.ResetPasswordAsync(
                                identity.IdentityId,
                                token,
                                request.NewPassword,
                                innerCt);

                        if (!resetResult.Succeeded)
                        {
                            return new ResetOutcome(resetResult, null);
                        }

                        var touch =
                            await _identity.RecordCredentialChangeAsync(
                                identity.IdentityId,
                                changedAtUtc,
                                innerCt);

                        await _refreshTokens
                            .RevokeActiveTokensForUserAsync(
                                identity.IdentityId,
                                changedAtUtc,
                                request.IpAddress,
                                innerCt);

                        return new ResetOutcome(resetResult, touch);
                    },
                    ct);

        var result =
            reset.Password;

        if (!result.Succeeded)
        {
            _logger.LogWarning(
                "Password reset failed for identity {IdentityId}. Errors: {Errors}",
                identity.IdentityId,
                string.Join(
                    ", ",
                    result.Errors));

            return ResetPasswordResult.Fail(
                result.Errors,
                result.ErrorCodes);
        }

        var touchResult =
            reset.Touch!;

        if (!touchResult.Succeeded)
        {
            _logger.LogWarning(
                "Credential change timestamp update failed for identity {IdentityId}. Errors: {Errors}",
                identity.IdentityId,
                string.Join(
                    ", ",
                    touchResult.Errors));
        }

        /*
         * Preserve the previous behavior:
         * explicitly rotate the security stamp after successful reset (after the commit: it also drops the cached stamp).
         */
        var securityStampResult =
            await _identity.UpdateSecurityStampAsync(
                identity.IdentityId,
                ct);

        if (!securityStampResult.Succeeded)
        {
            _logger.LogWarning(
                "Security stamp update failed for identity {IdentityId}. Errors: {Errors}",
                identity.IdentityId,
                string.Join(
                    ", ",
                    securityStampResult.Errors));
        }

        _logger.LogInformation(
            "Password reset succeeded for identity {IdentityId}.",
            identity.IdentityId);

        return ResetPasswordResult.Ok();
    }

    private sealed record ResetOutcome(
        IdentityOperationResult Password,
        IdentityOperationResult? Touch);

    private static string NormalizeEmail(
        string email)
        => email
            .Trim()
            .ToLowerInvariant();
}

public sealed class ResetPasswordCommandValidator
    : AbstractValidator<ResetPasswordCommand>
{
    private readonly IPasswordSecurityService _passwordSecurityService;

    public ResetPasswordCommandValidator(
        IPasswordSecurityService passwordSecurityService)
    {
        _passwordSecurityService = passwordSecurityService;

        RuleFor(x => x.Email)
            .NotEmpty()
            .MaximumLength(320)
            .EmailAddress();

        RuleFor(x => x.Token)
            .NotEmpty();

        RuleFor(x => x.NewPassword)
            .NotEmpty()
            .WithMessage("Password is required.")
            .MinimumLength(8)
            .WithMessage("Password must be at least 8 characters long.")
            .CustomAsync(ValidatePasswordSecurityAsync);

        RuleFor(x => x.ConfirmPassword)
            .Equal(x => x.NewPassword);
    }

    // Same policy as RegisterCommandValidator, via the same abstraction — a password
    // rejected at registration (breach, complexity, common pattern) must be rejected here
    // too, or a user could set exactly what registration would have refused.
    private async Task ValidatePasswordSecurityAsync(
        string password,
        ValidationContext<ResetPasswordCommand> context,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        // Only what the caller sent is compared (the e-mail address). This endpoint is anonymous, so it
        // must not look the account up and say "contains your name" for a stranger's guess; the
        // name check runs inside Identity after the reset token has proven control of the mailbox.
        var result = await _passwordSecurityService.ValidatePasswordAsync(
            password,
            new PasswordCheckContext(Email: context.InstanceToValidate.Email),
            cancellationToken);

        if (result.IsValid)
        {
            return;
        }

        foreach (var error in result.Errors)
        {
            context.AddFailure(new ValidationFailure(
                nameof(ResetPasswordCommand.NewPassword),
                error.Message)
            {
                ErrorCode = error.Code
            });
        }
    }
}
