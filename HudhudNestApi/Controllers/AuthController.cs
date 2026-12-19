using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Auth.Commands.ForgotPassword;
using HudhudNestApi.Application.Auth.Commands.Login;
using HudhudNestApi.Application.Auth.Commands.Logout;
using HudhudNestApi.Application.Auth.Commands.RefreshToken;
using HudhudNestApi.Application.Auth.Commands.Register;
using HudhudNestApi.Application.Auth.Commands.ResetPassword;
using HudhudNestApi.Application.Auth.Commands.SocialLogin;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Security;
using HudhudNestApi.Security.Auth;

namespace HudhudNestApi.Controllers;

[ApiController]
[Route("api/[controller]")]
[Produces("application/json")]
// Auth responses carry tokens, challenge ids and account status: never stored by a browser or a proxy.
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController : ControllerBase
{
    private readonly ISender _sender;
    private readonly IJwtTokenSettings _jwtSettings;
    private readonly ILogger<AuthController> _logger;

    // ILoginIdentityService was injected only so the login failure path could look the
    // account up and report its attempt count and lockout state. That lookup is gone
    // (see the Login method), and with it the controller's reason to reach past MediatR
    // into the identity store at all.
    public AuthController(
        ISender sender,
        IJwtTokenSettings jwtSettings,
        ILogger<AuthController> logger)
    {
        _sender = sender;
        _jwtSettings = jwtSettings;
        _logger = logger;
    }

    // POST /api/auth/register
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-register")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(
        [FromBody] RegisterRequest dto,
        CancellationToken ct)
    {
        var result = await _sender.Send(new RegisterCommand(
            FirstName: dto.FirstName,
            LastName: dto.LastName,
            Email: dto.Email,
            Password: dto.Password,
            PrivacyPolicyAccepted: dto.PrivacyPolicyAccepted,
            PrivacyPolicyVersion: dto.PrivacyPolicyVersion,
            ConsentSource: dto.ConsentSource,
            TermsAccepted: dto.TermsAccepted,
            TermsVersion: dto.TermsVersion,
            Language: dto.Language,
            AcquisitionSource: dto.AcquisitionSource,
            AcquisitionMedium: dto.AcquisitionMedium,
            AcquisitionCampaign: dto.AcquisitionCampaign,
            ReferralCode: dto.ReferralCode,
            ReferralJourneyId: dto.ReferralJourneyId,
            NewsletterOptIn: dto.NewsletterOptIn), ct);

        if (result.Conflict)
            return Conflict(new { message = result.Message, code = RegisterResult.EmailConflictCode });

        if (!result.Success)
            return BadRequest(new { errors = result.Errors, errorCodes = result.ErrorCodes });

        return StatusCode(StatusCodes.Status201Created, new
        {
            message = result.Message,
            userId = result.UserId,
            // False when the account exists but the provider did not accept the
            // confirmation mail; the client must not tell the user a link was sent.
            confirmationEmailSent = result.ConfirmationEmailSent
        });
    }

    /// <summary>
    /// Authenticates a user with email and password.
    ///
    /// Every failure -- unknown address, wrong password, locked account -- answers with
    /// the same 401 and the same body, so the response cannot be used to discover which
    /// addresses are registered. Lockout state reaches the account owner by email.
    ///
    /// Status codes: 200 Success, 401 Authentication failed.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<LoginResponseDto>> Login(
        [FromBody] LoginRequest dto,
        CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest(new LoginResponseDto
            {
                Success = false,
                StatusCode = 400,
                Message = "Invalid request parameters",
                ErrorCode = LoginErrorCodes.InvalidRequest
            });
        }

        try
        {
            var ipAddress = GetClientIp();
            var result = await _sender.Send(new LoginCommand(
                Email: dto.Email,
                Password: dto.Password,
                IpAddress: ipAddress,
                Language: dto.Language), ct);

            if (result.EmailNotConfirmed)
            {
                // Only reachable after the right password (see LoginCommandHandler).
                return StatusCode(
                    StatusCodes.Status403Forbidden,
                    LoginResponseDto.EmailNotConfirmed());
            }

            if (result.Success)
            {
                _logger.LogInformation(
                    "Login succeeded from IP {IpAddress}.",
                    PiiMasking.MaskIp(ipAddress));

                // RELEASE-BLOCKERS-AR.md B-13: the refresh token now travels only in an
                // HttpOnly cookie, never in a body a script on the page could read.
                // LoginResponseDto.CreateSuccess is kept as-is (see LoginResponseContractTests)
                // — its RefreshToken member is deliberately not set here rather than removed
                // from the DTO, since other callers of that factory are unaffected by this
                // endpoint's choice to withhold it.
                RefreshTokenCookie.Attach(
                    Response,
                    result.RefreshToken,
                    _jwtSettings.RefreshTokenDays);

                var response = new LoginResponseDto
                {
                    Success = true,
                    StatusCode = 200,
                    Message = "Login successful",
                    AccessToken = result.AccessToken,
                    RefreshToken = null,
                    ExpiresIn = result.ExpiresIn
                };

                return Ok(response);
            }

            // SECURITY FIX: every failure now answers with one identical 401.
            //
            // This used to call GetFailedLoginResponse, which looked the account up and
            // then branched: a registered address came back with its real
            // failedAttemptCount, or with 423 Locked when it was locked out, while an
            // unregistered one came back with a bare 401. Status code and body together
            // told an anonymous caller whether an address had an account -- the exact
            // oracle the comment below this method says was deliberately avoided by not
            // shipping a check-lockout endpoint. It leaked through the login response
            // instead.
            //
            // Attempt counts and lockout state are still reported to the account owner,
            // through the security alert emails LoginCommandHandler sends. Dropping the
            // lookup also removes four database round-trips from every failed login.
            return StatusCode(
                StatusCodes.Status401Unauthorized,
                LoginResponseDto.CreateInvalidCredentials());
        }
        catch (Exception ex) when (ex is HudhudNestApi.Application.Common.Exceptions.ValidationException
                                       or FluentValidation.ValidationException)
        {
            // Launch audit A2-004: a malformed email (e.g. a phone number typed into the email
            // field) failed LoginCommand validation and fell into the catch-all below as a 500
            // "contact support". It is a bad request, answered like the ModelState branch above.
            return BadRequest(new LoginResponseDto
            {
                Success = false,
                StatusCode = 400,
                Message = "Invalid request parameters",
                ErrorCode = LoginErrorCodes.InvalidRequest
            });
        }
        catch (SessionLockTimeoutException)
        {
            // Another session operation of this account (refresh, sign-out, password change...) held the session lock for
            // longer than the lock timeout. Nothing was issued or stored: no token, no cookie, no device binding. The
            // person may press sign-in again; the server never retries by itself.
            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new LoginResponseDto
                {
                    Success = false,
                    StatusCode = 503,
                    Message = "Sign-in could not be completed right now. Try again.",
                    ErrorCode = LoginErrorCodes.SessionLockTimeout
                });
        }
        catch (Exception ex) when (HudhudNestApi.Middleware.ExceptionHandlingMiddleware.IsDatabaseUnavailable(ex))
        {
            // QA phase 19 (P19-D07): a database outage is not a login bug. Let the exception handling
            // middleware answer 503 + Retry-After, as it does for every other endpoint, instead of the
            // generic 500 "contact support" below.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during login.");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new LoginResponseDto
                {
                    Success = false,
                    StatusCode = 500,
                    Message = "An error occurred during login. Please try again later.",
                    ErrorCode = LoginErrorCodes.ServerError,
                    ErrorType = LoginErrorType.ServerError,
                    RecommendedAction = "contact-support"
                });
        }
    }

    // NOTE: an anonymous GET /auth/check-lockout endpoint was deliberately NOT added.
    // Answering "is this email locked?" without credentials distinguishes registered from
    // unregistered addresses and hands attackers a free user-enumeration oracle.
    //
    // The login response used to carry isAccountLocked/lockoutEndTimeUtc on the theory
    // that whoever submitted the address had already proved they knew it. That was
    // wrong: submitting an address proves nothing, so the login response was the same
    // oracle by a different route. It now answers identically either way, and lockout
    // state is delivered to the account owner's inbox instead.

    // POST /api/auth/forgot-password
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-password-reset")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ForgotPassword(
        [FromBody] ForgotPasswordRequest dto,
        CancellationToken ct)
    {
        var result = await _sender.Send(new ForgotPasswordCommand(
            Email: dto.Email,
            RequestScheme: Request.Scheme,
            RequestHost: Request.Host.Value,
            Language: dto.Language), ct);

        if (!result.Success)
            return BadRequest(new { message = result.Message });

        return Ok(new { message = result.Message });
    }

    // POST /api/auth/reset-password
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-password-reset")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResetPassword(
        [FromBody] ResetPasswordRequest dto,
        CancellationToken ct)
    {
        var result = await _sender.Send(new ResetPasswordCommand(
            Email: dto.Email,
            Token: dto.Token,
            NewPassword: dto.NewPassword,
            ConfirmPassword: dto.ConfirmPassword,
            IpAddress: GetClientIp()), ct);

        if (result.Conflict)
            return Conflict(new { message = result.Message });

        if (!result.Success)
        {
            if (result.Errors.Count > 0)
                return BadRequest(new { errors = result.Errors, errorCodes = result.ErrorCodes });

            return BadRequest(new { message = result.Message });
        }

        return Ok(new { message = result.Message });
    }

    // POST /api/auth/refresh
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-refresh")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(
        [FromBody] RefreshRequest? dto,
        CancellationToken ct)
    {
        // RELEASE-BLOCKERS-AR.md B-13: the token a real browser client presents now arrives
        // only via the refresh_token cookie — dto/dto.RefreshToken exists purely so a
        // transitional or non-browser caller (internal tooling, a mobile client not yet
        // verified against the cookie flow) can still assert an explicit value. See
        // RefreshTokenCookie.Read's doc comment for why the explicit value wins when present.
        var refreshToken = RefreshTokenCookie.Read(Request, dto?.RefreshToken);

        if (refreshToken is null)
            return Unauthorized(new { message = "No refresh token was supplied." });

        var result = await _sender.Send(new RefreshTokenCommand(
            RefreshToken: refreshToken,
            IpAddress: GetClientIp()), ct);

        if (!result.Success)
        {
            // The cookie the browser holds is expired, revoked or unknown: it can never work again.
            // Left in place, CookieCsrfProtectionMiddleware keeps treating every later unsafe request
            // (including the anonymous login) as cookie-authenticated and demands a CSRF header the
            // SPA no longer has, so the user is locked out with 403 until the cookie expires.
            RefreshTokenCookie.Clear(Response);
            return Unauthorized(new { message = result.Message, errorCode = result.ErrorCode });
        }

        RefreshTokenCookie.Attach(Response, result.RefreshToken, _jwtSettings.RefreshTokenDays);

        return Ok(new
        {
            accessToken = result.AccessToken,
            expiresIn = result.ExpiresIn
        });
    }

    // POST /api/auth/logout
    //
    // Works with a valid Bearer access token OR with the refresh_token cookie alone. It used to
    // be [Authorize]: once the 30-minute access token had expired, logout answered 401, left the
    // HttpOnly cookie in place and the refresh token valid, so the next page load silently
    // restored the session (and the SPA deliberately does not refresh-and-retry a logout).
    //
    // CSRF: a request authenticated by a Bearer header is exempt in CookieCsrfProtectionMiddleware
    // (the browser never attaches that header on its own). A request that carries only the
    // ambient cookie is NOT exempt, so a cross-site page still cannot log a victim out: it needs
    // the antiforgery header exactly like POST /api/auth/refresh.
    [AllowAnonymous]
    [HttpPost("logout")]
    [EnableRateLimiting("auth-logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(
        [FromBody] RefreshRequest? dto,
        CancellationToken ct)
    {
        // Null when the access token is missing, expired or invalid; the command then
        // identifies the owner from the refresh token itself.
        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : null;

        var refreshToken = RefreshTokenCookie.Read(Request, dto?.RefreshToken);

        if (refreshToken is not null)
        {
            try
            {
                await _sender.Send(new LogoutCommand(
                    UserId: userId,
                    RefreshToken: refreshToken,
                    IpAddress: GetClientIp(),
                    PushToken: dto?.PushToken), ct);
            }
            catch (SessionLockTimeoutException)
            {
                // Nothing was changed: the session is still alive on the server. Say so (the client reports "not
                // confirmed" and may try again) and leave the cookie alone, it still identifies the live session.
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new { code = "LOGOUT_NOT_CONFIRMED", message = "The sign-out could not be completed right now. Try again." });
            }
        }

        // Clear unconditionally by default: an already-expired/missing cookie costs nothing to clear
        // again, and the browser's session must not keep offering a token client-side has
        // no way to inspect or know is now meaningless.
        //
        // clearCookie: false (sent by newer clients only) leaves the cookie alone. The answer to an old sign-out can
        // arrive after the browser already holds the cookie of a NEWER sign-in, and a deletion sent now would wipe it.
        // Those clients sign in again with their own anti-forgery token, so a dead cookie left behind does not block
        // them. A client that does not send the field (every released app and web version) keeps the deletion.
        if (dto?.ClearCookie != false)
        {
            RefreshTokenCookie.Clear(Response);
        }

        return NoContent();
    }

    // POST /api/auth/social/google
    [HttpPost("social/google")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SocialLoginGoogle(
        [FromBody] GoogleLoginRequest dto,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.IdToken))
            return BadRequest(new { message = "idToken is required." });

        var result = await _sender.Send(new SocialLoginCommand(
            GoogleIdToken: dto.IdToken,
            AppleIdentityToken: null,
            AppleAuthorizationCode: null,
            AppleFirstName: null,
            AppleLastName: null,
            IpAddress: GetClientIp(),
            ReferralCode: dto.ReferralCode,
            ReferralJourneyId: dto.ReferralJourneyId), ct);

        if (!result.Success)
            return BadRequest(new { message = result.Message });

        RefreshTokenCookie.Attach(Response, result.RefreshToken, _jwtSettings.RefreshTokenDays);

        return Ok(new
        {
            accessToken = result.AccessToken,
            expiresIn = result.ExpiresIn
        });
    }

    // POST /api/auth/social/apple
    [HttpPost("social/apple")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SocialLoginApple(
        [FromBody] AppleLoginRequest dto,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.IdentityToken))
            return BadRequest(new { message = "identityToken is required." });

        var result = await _sender.Send(new SocialLoginCommand(
            GoogleIdToken: null,
            AppleIdentityToken: dto.IdentityToken,
            AppleAuthorizationCode: dto.AuthorizationCode,
            AppleFirstName: dto.FirstName,
            AppleLastName: dto.LastName,
            AppleNonce: dto.Nonce,
            IpAddress: GetClientIp(),
            ReferralCode: dto.ReferralCode,
            ReferralJourneyId: dto.ReferralJourneyId), ct);

        if (!result.Success)
            return BadRequest(new { message = result.Message });

        RefreshTokenCookie.Attach(Response, result.RefreshToken, _jwtSettings.RefreshTokenDays);

        return Ok(new
        {
            accessToken = result.AccessToken,
            expiresIn = result.ExpiresIn
        });
    }

    // ============ Helper Methods ============

    // SECURITY FIX: this used to read X-Forwarded-For / X-Real-IP straight off the
    // request. Those headers are attacker-controlled, so anyone could forge the IP
    // recorded in audit logs, on RefreshToken.CreatedByIp, and in the "sign-in from
    // a new location" security alerts sent to users.
    //
    // The trusted value is already available here: AddTrustedForwardedHeaders
    // configures a KnownProxies/KnownNetworks allowlist (mandatory in Staging and
    // Production) and app.UseForwardedHeaders() has resolved RemoteIpAddress from
    // it before the request reaches this controller. Reading the raw header bypassed
    // that whole trust boundary. This now matches UsersController/PropertiesController.
    private string? GetClientIp()
        => HttpContext.Connection.RemoteIpAddress?.ToString();
}

// HTTP request DTOs kept in API layer to preserve the public API shape.
//
// PrivacyPolicyAccepted/TermsAccepted and their versions are required: RegisterCommandValidator
// rejects a registration that omits them or sends false (QA Phase 5, P5-D04). The defaults only
// let the body deserialize, so the answer is a 422 with a stable code and not a binding error.
public sealed record RegisterRequest(
    string FirstName,
    string LastName,
    string Email,
    string Password,
    bool PrivacyPolicyAccepted = false,
    string? PrivacyPolicyVersion = null,
    string? ConsentSource = null,
    bool TermsAccepted = false,
    string? TermsVersion = null,
    // Site language the client is showing ("ar", "en", "de", "tr"); picks the language of the
    // confirmation mail. Optional: an older client omits it and gets the bilingual message.
    string? Language = null,
    // Growth engine P4: UTM tags the app kept from the landing URL (optional, tags only).
    string? AcquisitionSource = null,
    string? AcquisitionMedium = null,
    string? AcquisitionCampaign = null,
    // Growth engine P5: invitation code from a "?ref=" link (optional).
    string? ReferralCode = null,
    // Optional id the browser made when it captured the code; ties the sign-up to the link click in the logs.
    string? ReferralJourneyId = null,
    // Optional, separate marketing consent from an unchecked box; starts a double opt-in (default false).
    bool NewsletterOptIn = false);

public sealed record LoginRequest(
    string Email,
    string Password,
    string? Language = null);

public sealed record GoogleLoginRequest(
    string IdToken,
    // Optional invitation code; used ONLY when this sign-in creates a brand-new account.
    string? ReferralCode = null,
    string? ReferralJourneyId = null);

public sealed record AppleLoginRequest(
    string IdentityToken,
    string? AuthorizationCode,
    string? FirstName,
    string? LastName,
    // Raw (unhashed) nonce the client passed to AppleID.auth.init — see B-16 in
    // RELEASE-BLOCKERS-AR.md. Optional at the DTO level so a malformed/old request still
    // deserializes; AppleTokenVerifier is what actually enforces it once the frontend sends it.
    string? Nonce = null,
    // Optional invitation code; used ONLY when this sign-in creates a brand-new account.
    string? ReferralCode = null,
    string? ReferralJourneyId = null);
// Optional now (RELEASE-BLOCKERS-AR.md B-13): a real browser client sends no body at all —
// the refresh_token cookie carries the value. RefreshToken remains so a transitional or
// non-browser caller (internal tooling, a mobile client pending its own cookie verification)
// can still assert an explicit token; see RefreshTokenCookie.Read.
public sealed record RefreshRequest(
    string? RefreshToken = null,
    // Logout only: the app's push token, unbound together with the session. Ignored by refresh.
    string? PushToken = null,
    // Logout only: false = do not send the Set-Cookie that deletes the refresh cookie. Absent or true = delete (the
    // behaviour of every client released before this field existed). Ignored by refresh.
    bool? ClearCookie = null);

public sealed record ForgotPasswordRequest(
    string Email,
    string? Language = null);

public sealed record ResetPasswordRequest(
    string Email,
    string Token,
    string NewPassword,
    string ConfirmPassword);

