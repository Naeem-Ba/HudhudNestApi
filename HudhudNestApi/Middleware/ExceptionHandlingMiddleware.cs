using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Middleware;

/// <summary>
/// Centralized exception handler middleware.
/// Catches all unhandled exceptions and returns structured JSON responses.
///
/// NEW FILE: Replaces the inline lambda in Program.cs which had issues:
/// 1. app.UseDeveloperExceptionPage() was called in Production (security risk!)
/// 2. Access-Control-Allow-Origin: * manually added (bypasses CORS policy)
/// 3. No structured error format
///
/// Register in Program.cs BEFORE all other middleware:
///   app.UseMiddleware&lt;ExceptionHandlingMiddleware&gt;();
/// </summary>
public sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    private readonly IHostEnvironment _env;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public ExceptionHandlingMiddleware(
        RequestDelegate next,
        ILogger<ExceptionHandlingMiddleware> logger,
        IHostEnvironment env)
    {
        _next = next;
        _logger = logger;
        _env = env;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (ValidationException ex)
        {
            // 422 — fluentvalidation errors from ValidationBehavior
            _logger.LogWarning("Validation errors: {@Errors}", ex.Errors);

            await WriteJson(context, StatusCodes.Status422UnprocessableEntity, new
            {
                title = "Validation Error",
                status = StatusCodes.Status422UnprocessableEntity,
                errors = ex.Errors,

                // Same shape as "errors", aligned index-for-index, carrying the stable
                // code for each message so a localised client can translate rather than
                // print the server's English.
                errorCodes = ex.ErrorCodes
            });
        }
        catch (FluentValidation.ValidationException ex)
        {
            // Safety net. ValidationBehavior normally converts FluentValidation
            // results into the application's own ValidationException above, so
            // reaching here means a validator threw from inside a rule instead
            // of reporting through the context (see RegisterCommandValidator).
            // Without this catch such a throw became an opaque HTTP 500 — the
            // caller lost the reason their input was rejected.
            _logger.LogWarning(
                "A validator threw FluentValidation.ValidationException instead of reporting " +
                "failures through the validation context for {Method} {Path}. Errors: {@Errors}",
                context.Request.Method,
                context.Request.Path,
                ex.Errors.Select(failure => failure.ErrorMessage));

            var grouped = ex.Errors
                .GroupBy(failure => failure.PropertyName)
                .ToList();

            var errors = grouped.ToDictionary(
                group => group.Key,
                group => group.Select(failure => failure.ErrorMessage).ToArray());

            var errorCodes = grouped.ToDictionary(
                group => group.Key,
                group => group.Select(failure => failure.ErrorCode ?? string.Empty).ToArray());

            await WriteJson(context, StatusCodes.Status422UnprocessableEntity, new
            {
                title = "Validation Error",
                status = StatusCodes.Status422UnprocessableEntity,
                errors,
                errorCodes
            });
        }
        catch (NotFoundException ex)
        {
            _logger.LogInformation(
                "Resource not found: {Message}",
                ex.Message);

            await WriteJson(context, StatusCodes.Status404NotFound, new
            {
                title = "Not Found",
                status = StatusCodes.Status404NotFound,
                message = ex.Message,
                code = ex.Code
            });
        }
        catch (ConflictException ex)
        {
            _logger.LogInformation(
                "Conflict: {Message}",
                ex.Message);

            await WriteJson(context, StatusCodes.Status409Conflict, new
            {
                title = "Conflict",
                status = StatusCodes.Status409Conflict,
                message = ex.Message,
                code = ex.Code
            });
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // RELEASE-BLOCKERS-AR.md B-9: Property now carries an xmin concurrency token, so
            // two writers racing the same row raise this instead of silently letting the
            // second SaveChangesAsync overwrite the first. Without this catch, that race
            // surfaced as an unhandled 500 — trading silent data loss for a crash is not the
            // fix B-9 asked for; the caller needs a 409 it can react to (reload and retry).
            _logger.LogInformation(
                ex,
                "Concurrency conflict for {Method} {Path}",
                context.Request.Method,
                context.Request.Path);

            await WriteJson(context, StatusCodes.Status409Conflict, new
            {
                title = "Conflict",
                status = StatusCodes.Status409Conflict,
                message = "تم تعديل هذا العنصر من قبل مستخدم أو عملية أخرى في نفس اللحظة. " +
                    "أعد تحميل البيانات وحاول مرة أخرى.",
                // Stable code: the client shows this in the reader's language (the message is Arabic only).
                code = "CONCURRENCY_CONFLICT"
            });
        }
        catch (AntiforgeryValidationException ex)
        {
            // RELEASE-BLOCKERS-AR.md B-18: CookieCsrfProtectionMiddleware's
            // IAntiforgery.ValidateRequestAsync throws this for a missing/invalid/mismatched
            // X-XSRF-TOKEN. Left uncaught it fell through to the generic Exception handler
            // below as an unexplained 500 -- the request was correctly blocked either way
            // (this middleware runs, and throws, before the controller action ever executes),
            // but the caller had no way to tell "you forgot the CSRF token" from "the server
            // is broken". 403, not 401: the caller may well be authenticated (the refresh
            // cookie can be valid); what is missing is proof the request came from a page
            // that fetched a token, which is an authorization concern, not identity.
            _logger.LogWarning(
                "CSRF validation failed for {Method} {Path}: {Message}",
                context.Request.Method,
                context.Request.Path,
                ex.Message);

            await WriteJson(context, StatusCodes.Status403Forbidden, new
            {
                title = "Forbidden",
                status = StatusCodes.Status403Forbidden,
                message = "طلب غير آمن: رمز CSRF مفقود أو غير صالح. أعد تحميل الصفحة وحاول مرة أخرى.",
                code = "CSRF_VALIDATION_FAILED"
            });
        }
        catch (ChallengeRequiredException ex)
        {
            // 428 - the request must carry a human-check token (see SubmitPublicLeadCommandHandler). No personal data here.
            _logger.LogInformation("Verification step required: {Code}", ex.Code);

            await WriteJson(context, StatusCodes.Status428PreconditionRequired, new
            {
                title = "Verification Required",
                status = StatusCodes.Status428PreconditionRequired,
                message = ex.Message,
                code = ex.Code,
                siteKey = ex.SiteKey
            });
        }
        catch (TooManyRequestsException ex)
        {
            // 429 - a data-dependent limit (e.g. messages already sent about one listing), as opposed to the
            // per-minute HTTP limiter, which answers before the request reaches a handler.
            _logger.LogInformation("Rate limit by rule {Code}: {Message}", ex.Code, ex.Message);

            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(ex.RetryAfter.TotalSeconds)).ToString(
                System.Globalization.CultureInfo.InvariantCulture);

            await WriteJson(context, StatusCodes.Status429TooManyRequests, new
            {
                title = "Too Many Requests",
                status = StatusCodes.Status429TooManyRequests,
                message = ex.Message,
                code = ex.Code
            });
        }
        catch (ForbiddenException ex)
        {
            _logger.LogWarning(
                "Forbidden operation: {Message}",
                ex.Message);

            await WriteJson(context, StatusCodes.Status403Forbidden, new
            {
                title = "Forbidden",
                status = StatusCodes.Status403Forbidden,
                message = ex.Message,

                // Lets a localised client translate rather than print the server's
                // English — same idea as ValidationException.ErrorCodes above. Null
                // for the (older) call sites that never set one.
                code = ex.Code
            });
        }
        catch (InvalidStateTransitionException ex)
        {
            // 409 — an action was attempted while the entity is in a status that does not
            // allow it (e.g. accepting a ServiceRequest twice). Caught before the generic
            // DomainException clause below since C# picks the first matching catch and this
            // is the more specific type — see InvalidStateTransitionException's remarks for
            // why this is 409 rather than the 400 every other DomainException maps to.
            _logger.LogInformation("Invalid state transition: {Message}", ex.Message);

            await WriteJson(context, StatusCodes.Status409Conflict, new
            {
                title = "Conflict",
                status = StatusCodes.Status409Conflict,
                message = ex.Message,
                code = ex.Code
            });
        }
        catch (DomainException ex)
        {
            // 400 — business rule violation from Domain layer
            _logger.LogWarning("Domain error: {Message}", ex.Message);

            await WriteJson(context, StatusCodes.Status400BadRequest, new
            {
                title = "Business Rule Violation",
                status = StatusCodes.Status400BadRequest,
                message = ex.Message
            });
        }
        catch (HudhudNestApi.Application.Payments.PaymentUnavailableException ex)
        {
            // 503 with a stable code: payments are switched off, or the provider could not take the request. The client
            // shows "payments are not available right now" — never a failed or a paid state, because nothing was decided.
            _logger.LogWarning("Payments unavailable: {Code}", ex.Code);

            context.Response.Headers.RetryAfter = "60";
            await WriteJson(context, StatusCodes.Status503ServiceUnavailable, new
            {
                title = "Payments Unavailable",
                status = StatusCodes.Status503ServiceUnavailable,
                message = ex.Message,
                code = ex.Code
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            // 403 — ownership check failed in handler
            _logger.LogWarning(
                "Unauthorized access: {Message}",
                ex.Message);

            await WriteJson(context, StatusCodes.Status403Forbidden, new
            {
                title = "Forbidden",
                status = StatusCodes.Status403Forbidden,
                message = ex.Message
            });
        }
        catch (HudhudNestApi.Application.Auth.Commands.Logout.SessionLockTimeoutException ex)
        {
            // Another operation on the same account (refresh, sign-out, password change...) held the account's session
            // lock longer than the lock timeout, or the lock was lost to a deadlock. The operation was rolled back as a
            // whole: no session issued, no password or phone changed. It is a temporary condition, so 503 with a stable
            // code, not a generic 500 that looks like a defect. No Retry-After: the server never retries by itself, and
            // the person decides whether to try again. (Login and sign-out keep their own, richer answers in their
            // controllers.)
            _logger.LogWarning(
                "Session lock not available for {Method} {Path}: {Message}",
                context.Request.Method,
                context.Request.Path,
                ex.Message);

            await WriteJson(context, StatusCodes.Status503ServiceUnavailable, new
            {
                title = "Service Unavailable",
                status = StatusCodes.Status503ServiceUnavailable,
                message = "The request could not be completed right now and nothing was changed. Try again.",
                code = "SESSION_LOCK_TIMEOUT"
            });
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        })
        {
            // Launch audit A2-003: two requests raced past a handler's "does it exist?" check and the
            // unique index stopped the second one (double-click on favorite, agency create, ...). The
            // data is intact; the loser gets the same 409 the handler would have returned.
            _logger.LogInformation(
                "Unique constraint {Constraint} rejected a concurrent duplicate for {Method} {Path}",
                ((PostgresException)ex.InnerException!).ConstraintName,
                context.Request.Method,
                context.Request.Path);

            await WriteJson(context, StatusCodes.Status409Conflict, new
            {
                title = "Conflict",
                status = StatusCodes.Status409Conflict,
                message = "هذا العنصر موجود مسبقاً.",
                code = "DUPLICATE"
            });
        }
        catch (Exception ex) when (IsRequestBodyTooLarge(ex))
        {
            // Audit 2026-12-17. A body past [RequestSizeLimit] / MaxRequestBodySize makes Kestrel throw
            // BadHttpRequestException (StatusCode 413) while the JSON is bound; nothing mapped it, so it
            // fell into the generic catch below and an anonymous caller could fill the log with ERROR
            // "Unhandled exception" and the 5xx metrics. It is the caller's input, not a server fault.
            // Only the 413 case is handled here: other BadHttpRequestException statuses keep their old path.
            // The body is never logged (it can hold personal data).
            _logger.LogWarning(
                "Request body too large for {Method} {Path} (declared length {ContentLength})",
                context.Request.Method,
                context.Request.Path,
                context.Request.ContentLength);

            await WriteJson(context, StatusCodes.Status413PayloadTooLarge, new
            {
                title = "Payload Too Large",
                status = StatusCodes.Status413PayloadTooLarge,
                message = "حجم الطلب أكبر من الحد المسموح.",
                code = "PAYLOAD_TOO_LARGE"
            });
        }
        catch (Exception ex) when (IsRejectedInputValue(ex, out var sqlState))
        {
            // Safety net (QA Phase 8, P8-D01; widened by launch audit A2-006). Validators are the first
            // line, but a value the database cannot store or compare - a number past a column's
            // precision, a NUL character in text, a string longer than its column - is always the
            // caller's input, never a server fault. It arrives wrapped in DbUpdateException on save
            // and as a bare PostgresException on a query (e.g. ?countryCode=a%00b on a public lookup).
            _logger.LogWarning(
                "Database rejected a value for {Method} {Path}: {SqlState}",
                context.Request.Method,
                context.Request.Path,
                sqlState);

            await WriteJson(context, StatusCodes.Status422UnprocessableEntity, new
            {
                title = "Validation Error",
                status = StatusCodes.Status422UnprocessableEntity,
                message = "إحدى القيم المرسلة غير مقبولة (رقم كبير جداً أو نص يحوي رموزاً غير صالحة)."
            });
        }
        catch (Exception ex) when (!context.RequestAborted.IsCancellationRequested && IsDatabaseUnavailable(ex))
        {
            // Load-test finding D14. The database could not be reached or refused the connection (it is restarting,
            // failing over, or out of connections). That is a temporary condition of the service, not a bug in the
            // request, so it is a 503 with Retry-After - the answer clients, load balancers and uptime checks know to
            // retry - rather than a 500, which they count as a defect. Details stay in the log only.
            _logger.LogError(
                ex,
                "Database unavailable for {Method} {Path}",
                context.Request.Method,
                context.Request.Path);

            context.Response.Headers.RetryAfter = DatabaseUnavailableRetryAfterSeconds.ToString(
                System.Globalization.CultureInfo.InvariantCulture);

            await WriteJson(context, StatusCodes.Status503ServiceUnavailable, new
            {
                title = "Service Unavailable",
                status = StatusCodes.Status503ServiceUnavailable,
                message = "الخدمة غير متاحة مؤقتاً. أعد المحاولة بعد قليل.",
                code = "SERVICE_UNAVAILABLE"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unhandled exception for {Method} {Path}",
                context.Request.Method,
                context.Request.Path);

            var shouldExposeDetails =
                _env.IsDevelopment() ||
                _env.EnvironmentName == "Testing" ||
                _env.EnvironmentName == "CI";

            object body = shouldExposeDetails
                ? new
                {
                    title = "Internal Server Error",
                    status = StatusCodes.Status500InternalServerError,
                    message = ex.Message,
                    exception = ex.GetType().FullName,
                    detail = ex.StackTrace,
                    innerException = ex.InnerException?.Message,
                    innerExceptionType = ex.InnerException?.GetType().FullName
                }
                : new
                {
                    title = "Internal Server Error",
                    status = StatusCodes.Status500InternalServerError,
                    message = "An unexpected error occurred. Please try again later."
                };

            await WriteJson(context, StatusCodes.Status500InternalServerError, body);
        }
    }

    /// <summary>
    /// True when Kestrel (or the request-size limit feature) rejected the request because its body is larger than the
    /// allowed size. Decided by the exception's own status code, not by its type alone, so a malformed request
    /// (400) or any other <see cref="BadHttpRequestException"/> is not reported as 413.
    /// </summary>
    internal static bool IsRequestBodyTooLarge(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Seconds a client is asked to wait before retrying after a database outage.</summary>
    internal const int DatabaseUnavailableRetryAfterSeconds = 5;

    /// <summary>
    /// True when the failure (or something it wraps) means the database cannot be used right now: a connection that
    /// could not be opened or broke (Npgsql reports those as transient, non-server errors: socket, I/O, timeout, pool
    /// exhausted) or a server answer that says it is shutting down, starting up, or full. Query errors, constraint
    /// violations and bad input are not in this set.
    /// </summary>
    internal static bool IsDatabaseUnavailable(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case PostgresException postgres:
                    if (IsUnavailableSqlState(postgres.SqlState))
                    {
                        return true;
                    }

                    break;
                case NpgsqlException { IsTransient: true }:
                    return true;
                case AggregateException aggregate when aggregate.InnerExceptions.Any(IsDatabaseUnavailable):
                    return true;
            }
        }

        return false;
    }

    private static bool IsUnavailableSqlState(string? sqlState) =>
        sqlState is not null &&
        (sqlState.StartsWith("08", StringComparison.Ordinal) // connection exception class
         || sqlState is PostgresErrorCodes.TooManyConnections // 53300
             or PostgresErrorCodes.AdminShutdown // 57P01
             or PostgresErrorCodes.CrashShutdown // 57P02
             or PostgresErrorCodes.CannotConnectNow); // 57P03

    private static bool IsRejectedInputValue(Exception ex, out string? sqlState)
    {
        var postgres = ex as PostgresException ?? ex.InnerException as PostgresException;
        sqlState = postgres?.SqlState;
        return sqlState is PostgresErrorCodes.NumericValueOutOfRange
            or PostgresErrorCodes.CharacterNotInRepertoire
            or PostgresErrorCodes.StringDataRightTruncation;
    }

    private static Task WriteJson(HttpContext ctx, int statusCode, object body)
    {
        if (ctx.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        ctx.Response.StatusCode = statusCode;
        ctx.Response.ContentType = "application/json";

        return ctx.Response.WriteAsync(
            JsonSerializer.Serialize(body, _jsonOptions));
    }
}