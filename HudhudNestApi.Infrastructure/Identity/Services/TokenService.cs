using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Security;

namespace HudhudNestApi.Infrastructure.Identity.Services;

public sealed class TokenService : ITokenService
{
    private readonly JwtOptions _jwtOptions;

    public TokenService(
        IOptions<JwtOptions> jwtOptions)
    {
        _jwtOptions = jwtOptions.Value;
    }

    public string GenerateAccessToken(
        AccessTokenSubject subject,
        IReadOnlyCollection<string> roles)
        => GenerateAccessToken(subject, roles, mfaVerified: false);

    public string GenerateAccessToken(
        AccessTokenSubject subject,
        IReadOnlyCollection<string> roles,
        bool mfaVerified)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(roles);

        var claims = new List<Claim>
        {
            new(
                ClaimTypes.NameIdentifier,
                subject.IdentityId.ToString()),

            new(
                ClaimTypes.Email,
                subject.Email ?? string.Empty),

            // A phone account's user name is "ph-" + a lookup hash (PhoneIdentity): meaningless to a
            // person, so the name claim falls back to the email (or nothing) as for an account without one.
            new(
                ClaimTypes.Name,
                (subject.UserName is { } userName && !userName.StartsWith(PhoneIdentity.UserNamePrefix, StringComparison.Ordinal)
                    ? userName
                    : null)
                ?? subject.Email
                ?? string.Empty),

            new(
                CustomClaimTypes.SecurityStamp,
                subject.SecurityStamp
                ?? string.Empty)
        };

        if (mfaVerified)
        {
            claims.Add(new Claim(CustomClaimTypes.MfaVerified, "1"));
            claims.Add(new Claim(
                CustomClaimTypes.MfaVerifiedAt,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                ClaimValueTypes.Integer64));
        }

        foreach (var role in roles)
        {
            claims.Add(
                new Claim(
                    ClaimTypes.Role,
                    role));
        }

        var key =
            new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(
                    _jwtOptions.Key));

        var credentials =
            new SigningCredentials(
                key,
                SecurityAlgorithms.HmacSha256);

        var token =
            new JwtSecurityToken(
                issuer: _jwtOptions.Issuer,
                audience: _jwtOptions.Audience,
                claims: claims,
                expires:
                    GetAccessTokenExpiresAtUtc(),
                signingCredentials:
                    credentials);

        return new JwtSecurityTokenHandler()
            .WriteToken(token);
    }

    public string GenerateRefreshToken()
    {
        var randomBytes =
            RandomNumberGenerator.GetBytes(64);

        return Convert.ToBase64String(
            randomBytes);
    }

    public DateTime GetAccessTokenExpiresAtUtc()
        => DateTime.UtcNow.AddMinutes(
            _jwtOptions.AccessTokenMinutes);
}