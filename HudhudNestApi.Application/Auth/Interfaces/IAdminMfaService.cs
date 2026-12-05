namespace HudhudNestApi.Application.Auth.Interfaces;

public sealed record AdminMfaSetup(string Secret, string OtpAuthUri);

public sealed record AdminMfaStatus(bool Enrolled);

public sealed record AdminMfaVerifyResult(bool Succeeded, string? AccessToken, int ExpiresInSeconds, bool LockedOut);

/// <summary>
/// TOTP step-up for administrators (security audit 2026-12-05, B-01). A verified code yields an access token carrying
/// the <c>mfa</c> claim; the claim lives as long as that token, so a refresh asks again.
/// </summary>
public interface IAdminMfaService
{
    Task<AdminMfaStatus?> GetStatusAsync(Guid userId, CancellationToken ct);

    /// <summary>Creates (or replaces) the pending secret. Null when the account is not an administrator or is already enrolled.</summary>
    Task<AdminMfaSetup?> BeginSetupAsync(Guid userId, CancellationToken ct);

    /// <summary>Checks the first code against the pending secret, enables TOTP and returns one-time recovery codes. Null on a wrong code.</summary>
    Task<IReadOnlyList<string>?> ConfirmSetupAsync(Guid userId, string code, CancellationToken ct);

    /// <summary>Accepts an authenticator code or a recovery code and, on success, returns a fresh access token with the mfa claim.</summary>
    Task<AdminMfaVerifyResult> VerifyAsync(Guid userId, string code, string? ipAddress, CancellationToken ct);
}
