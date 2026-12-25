using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Security.AdminMfa;

namespace HudhudNestApi.Controllers;

/// <summary>TOTP enrolment and step-up for administrators (security audit 2026-12-05, B-01).</summary>
[ApiController]
[Route("api/auth/mfa")]
[Produces("application/json")]
[Authorize(Roles = RoleNames.Admin + "," + RoleNames.ProvinceAdmin)]
[AllowWithoutAdminMfa]
public sealed class AdminMfaController : ControllerBase
{
    private readonly IAdminMfaService _mfa;

    public AdminMfaController(IAdminMfaService mfa) => _mfa = mfa;

    public sealed record CodeRequest(string? Code, string? Permit = null);
    public sealed record SetupRequest(string? Permit);

    [HttpGet("status")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        if (!TryUserId(out var id)) return Unauthorized();
        var status = await _mfa.GetStatusAsync(id, ct);
        return status is null
            ? Forbid()
            : Ok(new { enrolled = status.Enrolled, permitRequired = status.PermitRequired, verified = User.HasClaim(Application.Common.Security.CustomClaimTypes.MfaVerified, "1") });
    }

    [HttpPost("setup")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Setup([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SetupRequest? request, CancellationToken ct)
    {
        if (!TryUserId(out var id)) return Unauthorized();
        var setup = await _mfa.BeginSetupAsync(id, request?.Permit, ct);
        return setup is null
            ? Conflict(new { code = "MFA_ALREADY_ENROLLED" })
            : Ok(new { secret = setup.Secret, otpAuthUri = setup.OtpAuthUri });
    }

    [HttpPost("confirm")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Confirm([FromBody] CodeRequest request, CancellationToken ct)
    {
        if (!TryUserId(out var id)) return Unauthorized();
        var codes = await _mfa.ConfirmSetupAsync(id, request.Code ?? string.Empty, request.Permit, ct);
        return codes is null
            ? BadRequest(new { code = "MFA_CODE_INVALID" })
            : Ok(new { recoveryCodes = codes });
    }

    [HttpPost("verify")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Verify([FromBody] CodeRequest request, CancellationToken ct)
    {
        if (!TryUserId(out var id)) return Unauthorized();
        var result = await _mfa.VerifyAsync(id, request.Code ?? string.Empty, HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        if (result.Succeeded)
            return Ok(new { accessToken = result.AccessToken, expiresIn = result.ExpiresInSeconds });

        return result.LockedOut
            ? StatusCode(StatusCodes.Status423Locked, new { code = "ACCOUNT_LOCKED" })
            : BadRequest(new { code = "MFA_CODE_INVALID" });
    }

    private bool TryUserId(out Guid id)
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out id);
}
