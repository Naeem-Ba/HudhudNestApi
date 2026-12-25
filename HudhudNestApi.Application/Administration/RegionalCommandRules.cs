using FluentValidation.Results;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;

namespace HudhudNestApi.Application.Administration;

/// <summary>
/// What every command of the regional surfaces must carry. Failures are collected, so the form can mark all of them at
/// once (422 with a code per field).
/// </summary>
public sealed class RegionalCommandRules
{
    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 1000;

    /// <summary>The owner reads this one, and it shares the length of the listing's own column.</summary>
    public const int MaxOwnerReasonLength = 500;

    private readonly List<ValidationFailure> _failures = [];

    public RegionalCommandRules Version(uint? version) => Require(version is not null, "expectedVersion", "VERSION_REQUIRED");

    public RegionalCommandRules ReasonCode(string? code, IReadOnlySet<string>? allowed = null) =>
        Require(code is not null && (allowed ?? DecisionReasonCodes.Selectable).Contains(code), "reasonCode", "REASON_CODE_UNKNOWN");

    public RegionalCommandRules Reason(string? reason, int maxLength = MaxReasonLength)
    {
        var text = reason?.Trim() ?? string.Empty;
        return Require(text.Length >= MinReasonLength && text.Length <= maxLength
            && !text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')), "reason", "REASON_LENGTH");
    }

    public RegionalCommandRules Evidence(IdentityVerificationMethod? method, string? reference) =>
        Require(method is { } m && Enum.IsDefined(m), "method", "METHOD_REQUIRED")
            .Require(reference?.Trim() is { Length: > 0 and <= AdministrativeAccessRequest.MaxReferenceLength } text && !text.Any(char.IsControl),
                "reference", "REFERENCE_REQUIRED");

    public RegionalCommandRules Require(bool valid, string field, string code)
    {
        if (!valid) _failures.Add(new ValidationFailure(field, code) { ErrorCode = code });
        return this;
    }

    public void ThrowIfInvalid()
    {
        if (_failures.Count > 0) throw new ValidationException(_failures);
    }
}
