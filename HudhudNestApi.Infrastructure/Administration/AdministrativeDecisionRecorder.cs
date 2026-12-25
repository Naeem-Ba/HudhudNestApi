using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>Adds decision rows to the current unit of work. There is no Save and no catch here on purpose.</summary>
internal sealed class AdministrativeDecisionRecorder : IAdministrativeDecisionRecorder
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;
    private readonly IHttpContextAccessor _http;

    public AdministrativeDecisionRecorder(AppDbContext db, TimeProvider clock, IHttpContextAccessor http)
    {
        _db = db;
        _clock = clock;
        _http = http;
    }

    public void Add(DecisionEntry entry, Guid centralActorId)
    {
        Add(Guid.NewGuid(), entry, new AdminScope.Central(centralActorId), DecisionContext.CentralCommand, requestHash: null);
    }

    /// <summary>A step no administrator takes, such as the end of an approved access request. The states name the people.</summary>
    public void AddSystem(DecisionEntry entry, Guid accountId) => _db.AdministrativeDecisions.Add(AdministrativeDecision.Record(
        Guid.NewGuid(), accountId, "System", null, null, entry.Action, entry.ResourceType, entry.ResourceId, entry.ResourceGovernorateId,
        JsonSerializer.Serialize(entry.PreviousState, Json), JsonSerializer.Serialize(entry.NewState, Json), entry.ReasonCode,
        CurrentCorrelationId(), DecisionSource.System, _clock.GetUtcNow().UtcDateTime));

    public AdministrativeDecision Add(Guid id, DecisionEntry entry, AdminScope scope, DecisionContext context, string? requestHash)
    {
        var province = scope as AdminScope.Governorate;
        var decision = AdministrativeDecision.Record(
            id, scope.ActorId, province is null ? RoleNames.Admin : RoleNames.ProvinceAdmin,
            province?.AssignmentId, province?.GovernorateId,
            entry.Action, entry.ResourceType, entry.ResourceId, entry.ResourceGovernorateId,
            JsonSerializer.Serialize(entry.PreviousState, Json), JsonSerializer.Serialize(entry.NewState, Json),
            entry.ReasonCode, context.CorrelationId ?? CurrentCorrelationId(), context.Source, _clock.GetUtcNow().UtcDateTime,
            entry.CaseId, entry.OverridesDecisionId,
            requestHash is null ? null : context.IdempotencyKey, requestHash);
        _db.AdministrativeDecisions.Add(decision);
        if (!string.IsNullOrWhiteSpace(entry.Reason))
            _db.AdministrativeDecisionReasons.Add(AdministrativeDecisionReason.For(id, entry.Reason.Trim()));
        return decision;
    }

    private string CurrentCorrelationId() =>
        _http.HttpContext?.Items["CorrelationId"] as string ?? _http.HttpContext?.TraceIdentifier ?? "none";
}
