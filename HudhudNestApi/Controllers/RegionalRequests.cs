using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Security.RegionalAdministration;

namespace HudhudNestApi.Controllers;

// Bodies of the regional commands. An unknown field is refused (400), so a client that sends a governorate, a status or
// an actor learns that it has no effect here instead of believing that it had one.

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReasonedCommand(uint? ExpectedVersion, string? ReasonCode, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VersionedCommand(uint? ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HideListingRequest(uint? ExpectedVersion, string? ReasonCode, string? Reason, Guid? CaseId, Guid? ReportId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaseDecisionRequest(uint? ExpectedVersion, CaseOutcome? Outcome, string? ReasonCode, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReportActionRequest(uint? ExpectedVersion, ReportDecision? Action, ListingReportOutcome? Outcome, string? ReasonCode, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProviderDecisionRequest(
    uint? ExpectedVersion, IReadOnlyList<ServiceCategory>? Categories, IReadOnlyList<int>? ServiceAreaGovernorateIds, string? ReasonCode, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewVisibilityRequest(bool? Hidden, string? ReasonCode, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReferralRequest(AdministrativeResourceType? ResourceType, Guid? ResourceId, string? ReasonCode, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClassificationRequest(uint? ExpectedVersion, int? GovernorateId, ClassificationEvidence? Evidence, string? ReasonCode, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateAssignmentRequest(Guid? UserId, int? GovernorateId, DateTimeOffset? ExpiresAt, string? Reason, bool LocalInterestAcknowledged);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OpenAccessRequestBody(
    uint? ExpectedVersion, AccessRequestKind? Kind, AccessRequestChannel? Channel, IdentityVerificationMethod? Method, string? Reference,
    Guid? ReplacesAssignmentId, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApproveAccessRequestBody(uint? ExpectedVersion, IdentityVerificationMethod? Method, string? Reference, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReverseDecisionRequest(string? ReasonCode, string? Reason);

/// <summary>What both regional controllers do with a request: check its shape, then hand it to the one engine.</summary>
public abstract class RegionalControllerBase : ControllerBase
{
    private readonly IAdministrativeDecisionEngine _engine;

    protected RegionalControllerBase(IAdministrativeDecisionEngine engine) => _engine = engine;

    protected static RegionalCommandRules Rules() => new();

    protected async Task<ActionResult<DecisionResultDto>> DecideAsync(AdministrativeCommand command, CancellationToken ct) =>
        Ok(await _engine.ExecuteAsync(command, HttpContext.RegionalScope(), HttpContext.DecisionContext(), ct));

    protected Task<ActionResult<DecisionResultDto>> DecideAsync(
        AdministrativeAction action, AdministrativeResourceType type, Guid id, ReasonedCommand body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).ReasonCode(body.ReasonCode).Reason(body.Reason).ThrowIfInvalid();
        return DecideAsync(new ResourceCommand(action, type, id, body.ExpectedVersion, body.ReasonCode!, body.Reason!.Trim()), ct);
    }

    protected Task<ActionResult<DecisionResultDto>> ApproveAgencyAsync(Guid id, VersionedCommand body, CancellationToken ct)
    {
        Rules().Version(body.ExpectedVersion).ThrowIfInvalid();
        return DecideAsync(new ResourceCommand(AdministrativeAction.ApproveOffice, AdministrativeResourceType.Agency, id,
            body.ExpectedVersion, "REQUIREMENTS_MET", null), ct);
    }

    /// <summary>One answer for everything that is not there for this caller.</summary>
    protected static T Found<T>(T? value) where T : class =>
        value ?? throw new Application.Common.Exceptions.NotFoundException("Resource not found.", AdministrationErrorCodes.NotFound);

    protected static AdministrativeResourceType ListingKind(string kind) => kind.ToLowerInvariant() switch
    {
        "property" => AdministrativeResourceType.Property,
        "short-stay" => AdministrativeResourceType.ShortStay,
        _ => throw new Application.Common.Exceptions.NotFoundException("Resource not found.", AdministrationErrorCodes.NotFound),
    };

    /// <summary>A range without an end would read the whole log; a year is enough for a page.</summary>
    protected static DecisionFilter DecisionRange(int? governorateId, Guid? actorId, string? action, DateTimeOffset? from, DateTimeOffset? to)
    {
        Rules().Require(from is null || to is null || (from <= to && to - from <= TimeSpan.FromDays(366)), "to", "RANGE_TOO_LONG").ThrowIfInvalid();
        return new DecisionFilter(governorateId, actorId, action, from?.UtcDateTime, to?.UtcDateTime);
    }
}
