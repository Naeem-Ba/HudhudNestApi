using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Identity.Entities;

namespace HudhudNestApi.Infrastructure.Identity.Services;

/// <summary>
/// TOTP for administrators on top of ASP.NET Identity's own authenticator support (no new package, no migration:
/// the key lives in AspNetUserTokens, the flag in AspNetUsers.TwoFactorEnabled).
/// Deliberately avoids UserManager.ResetAuthenticatorKeyAsync and SetTwoFactorEnabledAsync: both rotate the security
/// stamp, which would invalidate the very token the administrator is using to enrol.
/// </summary>
public sealed class AdminMfaService : IAdminMfaService
{
    private const string StoreProvider = "[AspNetUserStore]";
    private const string KeyName = "AuthenticatorKey";
    private const string Issuer = "HudhudNest";
    private const int RecoveryCodeCount = 8;

    private readonly UserManager<ApplicationUser> _users;
    private readonly ITokenService _tokens;
    private readonly IJwtTokenSettings _settings;
    private readonly IAuditLogService _audit;
    private readonly ILogger<AdminMfaService> _logger;

    public AdminMfaService(
        UserManager<ApplicationUser> users,
        ITokenService tokens,
        IJwtTokenSettings settings,
        IAuditLogService audit,
        ILogger<AdminMfaService> logger)
    {
        _users = users;
        _tokens = tokens;
        _settings = settings;
        _audit = audit;
        _logger = logger;
    }

    public async Task<AdminMfaStatus?> GetStatusAsync(Guid userId, CancellationToken ct)
    {
        var user = await FindAdminAsync(userId);
        return user is null ? null : new AdminMfaStatus(user.TwoFactorEnabled);
    }

    public async Task<AdminMfaSetup?> BeginSetupAsync(Guid userId, CancellationToken ct)
    {
        var user = await FindAdminAsync(userId);
        if (user is null || user.TwoFactorEnabled)
            return null;

        var secret = NewSecret();
        await _users.SetAuthenticationTokenAsync(user, StoreProvider, KeyName, secret);

        var label = Uri.EscapeDataString($"{Issuer}:{user.Email ?? user.Id.ToString()}");
        return new AdminMfaSetup(secret, $"otpauth://totp/{label}?secret={secret}&issuer={Issuer}&digits=6");
    }

    public async Task<IReadOnlyList<string>?> ConfirmSetupAsync(Guid userId, string code, CancellationToken ct)
    {
        var user = await FindAdminAsync(userId);
        if (user is null || user.TwoFactorEnabled || await _users.IsLockedOutAsync(user))
            return null;

        if (!await IsValidTotpAsync(user, code))
        {
            await _users.AccessFailedAsync(user);
            return null;
        }

        user.TwoFactorEnabled = true;
        var update = await _users.UpdateAsync(user);
        if (!update.Succeeded)
            return null;

        var codes = await _users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount);
        await _users.ResetAccessFailedCountAsync(user);
        await _audit.LogAsync(user.Id, AuditActions.AdminMfaEnabled, null, null, null, ct);
        return codes?.ToList();
    }

    public async Task<AdminMfaVerifyResult> VerifyAsync(Guid userId, string code, string? ipAddress, CancellationToken ct)
    {
        var user = await FindAdminAsync(userId);
        if (user is null || !user.TwoFactorEnabled)
            return new AdminMfaVerifyResult(false, null, 0, false);

        if (await _users.IsLockedOutAsync(user))
            return new AdminMfaVerifyResult(false, null, 0, true);

        var normalized = (code ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);
        var ok = IsSixDigits(normalized)
            ? await IsValidTotpAsync(user, normalized)
            : (await _users.RedeemTwoFactorRecoveryCodeAsync(user, code ?? string.Empty)).Succeeded;

        if (!ok)
        {
            await _users.AccessFailedAsync(user);
            await _audit.LogAsync(user.Id, AuditActions.AdminMfaFailed, ipAddress, null, null, ct);
            return new AdminMfaVerifyResult(false, null, 0, await _users.IsLockedOutAsync(user));
        }

        await _users.ResetAccessFailedCountAsync(user);
        var roles = await _users.GetRolesAsync(user);
        var token = _tokens.GenerateAccessToken(
            new AccessTokenSubject(user.Id, user.Email, user.UserName, user.SecurityStamp),
            roles.ToArray(),
            mfaVerified: true);

        await _audit.LogAsync(
            user.Id, AuditActions.AdminMfaVerified, ipAddress, null,
            JsonSerializer.Serialize(new { recoveryCode = !IsSixDigits(normalized) }), ct);

        return new AdminMfaVerifyResult(true, token, _settings.AccessTokenMinutes * 60, false);
    }

    private async Task<ApplicationUser?> FindAdminAsync(Guid userId)
    {
        var user = await _users.FindByIdAsync(userId.ToString());
        if (user is null || user.IsBanned)
            return null;
        return await _users.IsInRoleAsync(user, RoleNames.Admin) ? user : null;
    }

    private async Task<bool> IsValidTotpAsync(ApplicationUser user, string code)
        => IsSixDigits(code) &&
           await _users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code);

    private static bool IsSixDigits(string value)
        => value.Length == 6 && value.All(char.IsAsciiDigit);

    /// <summary>20 random bytes, RFC 4648 Base32 without padding: the shape Identity's authenticator provider reads.</summary>
    internal static string NewSecret()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = RandomNumberGenerator.GetBytes(20);
        var sb = new StringBuilder(32);
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }
}
