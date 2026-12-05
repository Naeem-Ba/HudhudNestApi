using HudhudNestApi.Application.Auth.Models;

namespace HudhudNestApi.Application.Common.Interfaces;

public interface ITokenService
{
    string GenerateAccessToken(
        AccessTokenSubject subject,
        IReadOnlyCollection<string> roles);

    /// <summary>Same token, plus the <c>mfa</c> claim when <paramref name="mfaVerified"/> is true (admin step-up).</summary>
    string GenerateAccessToken(
        AccessTokenSubject subject,
        IReadOnlyCollection<string> roles,
        bool mfaVerified);

    string GenerateRefreshToken();

    DateTime GetAccessTokenExpiresAtUtc();
}