using System.Text.Json;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Auth.Abstractions;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Auth.Services;

public sealed class AuthenticationSessionIssuer : IAuthenticationSessionIssuer
{
    private readonly ILoginIdentityService _identity;
    private readonly ITokenService _tokens;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly IJwtTokenSettings _settings;
    private readonly IAuditLogService _audit;
    private readonly ILogger<AuthenticationSessionIssuer> _logger;

    public AuthenticationSessionIssuer(
        ILoginIdentityService identity,
        ITokenService tokens,
        IRefreshTokenRepository refreshTokens,
        IJwtTokenSettings settings,
        IAuditLogService audit,
        ILogger<AuthenticationSessionIssuer> logger)
    {
        _identity = identity;
        _tokens = tokens;
        _refreshTokens = refreshTokens;
        _settings = settings;
        _audit = audit;
        _logger = logger;
    }

    public async Task<AuthenticationSessionResult> IssueAsync(
        AuthenticationSessionRequest request,
        CancellationToken cancellationToken)
    {
        var identity = request.Identity;
        if (identity.IsDeleted ||
            identity.IsBanned ||
            identity.LockoutEndUtc > DateTimeOffset.UtcNow)
        {
            ApplicationTelemetry.RecordAuthenticationStage("session_issuance", "rejected", request.AuthenticationMethod);
            return AuthenticationSessionResult.Failed("ACCOUNT_UNAVAILABLE");
        }

        var now = DateTime.UtcNow;
        if (request.LoginRecordingMode != SuccessfulLoginRecordingMode.None)
        {
            var recorded = await _identity.RecordSuccessfulLoginAsync(
                identity.IdentityId,
                now,
                cancellationToken);

            if (!recorded.Succeeded)
            {
                _logger.LogWarning(
                    "Authentication session state update failed. Method={AuthenticationMethod}, IdentityId={IdentityId}, ErrorCount={ErrorCount}",
                    request.AuthenticationMethod,
                    identity.IdentityId,
                    recorded.Errors.Count);

                if (request.LoginRecordingMode == SuccessfulLoginRecordingMode.Required)
                {
                    ApplicationTelemetry.RecordAuthenticationStage(
                        "session_issuance", "state_update_failed", request.AuthenticationMethod);
                    return AuthenticationSessionResult.Failed("SESSION_STATE_UPDATE_FAILED");
                }
            }
        }

        // What this sign-in is issued for. The stamp goes into the access token: that of the account row whose password
        // was checked (password sign-in), otherwise that of the snapshot the caller read. The credential version is what
        // the session store compares under the account's session lock: the fingerprint of the password hash that was
        // checked, otherwise the one in the snapshot.
        var credentialStamp = request.VerifiedSecurityStamp ?? identity.SecurityStamp;
        var credentialVersion = request.VerifiedCredentialVersion ?? identity.CredentialVersion;

        var roles = await _identity.GetRolesAsync(identity.IdentityId, cancellationToken);
        var subject = new AccessTokenSubject(
            identity.IdentityId,
            identity.Email,
            identity.UserName,
            credentialStamp);

        var accessToken = _tokens.GenerateAccessToken(subject, roles);
        var refreshToken = _tokens.GenerateRefreshToken();

        // The proof (a password check takes time and is made outside any lock) is compared with the account under the
        // account's session lock, in the same transaction that stores the session. If a password change, reset,
        // deletion... got in between, nothing is stored and nothing is returned: no cookie can be set for a session
        // that does not exist.
        var stored = await _refreshTokens.AddIfCredentialsUnchangedAsync(
            identity.IdentityId,
            credentialVersion,
            refreshToken,
            request.IpAddress,
            cancellationToken);

        if (!stored)
        {
            _logger.LogWarning(
                "Authentication session refused: the account changed after the credentials were checked. Method={AuthenticationMethod}, IdentityId={IdentityId}",
                request.AuthenticationMethod,
                identity.IdentityId);
            ApplicationTelemetry.RecordAuthenticationStage(
                "session_issuance", "credentials_changed", request.AuthenticationMethod);
            return AuthenticationSessionResult.Failed("CREDENTIALS_CHANGED");
        }

        await _audit.LogAsync(
            identity.IdentityId,
            AuditActions.Login,
            request.IpAddress,
            null,
            JsonSerializer.Serialize(new
            {
                authenticationMethod = request.AuthenticationMethod,
                success = true,
                timestamp = now
            }),
            cancellationToken);

        _logger.LogInformation(
            "Authentication session issued. Method={AuthenticationMethod}, IdentityId={IdentityId}",
            request.AuthenticationMethod,
            identity.IdentityId);

        ApplicationTelemetry.RecordAuthenticationStage("session_issuance", "success", request.AuthenticationMethod);

        return new AuthenticationSessionResult(
            true,
            accessToken,
            refreshToken,
            _tokens.GetAccessTokenExpiresAtUtc(),
            _settings.AccessTokenMinutes * 60);
    }
}
