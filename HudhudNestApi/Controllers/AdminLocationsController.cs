using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>Administration of the location catalog: review queue, edits, aliases, merge, archive, import, approval rules and history.</summary>
[ApiController]
[ServiceFilter(typeof(HudhudNestApi.Filters.AdminAuditFilter))]
[Route("api/admin/locations")]
[Authorize(Roles = RoleNames.Admin)]
public sealed class AdminLocationsController : ControllerBase
{
    private readonly ILocationAdminService _admin;
    private readonly ILocationLegacySync _sync;

    public AdminLocationsController(ILocationAdminService admin, ILocationLegacySync sync)
    {
        _admin = admin;
        _sync = sync;
    }

    [HttpGet("requests")]
    public async Task<IActionResult> Requests([FromQuery] string? status, [FromQuery] string? type, [FromQuery] int page = 1, [FromQuery] int pageSize = 30, CancellationToken ct = default)
    {
        var (items, total) = await _admin.GetRequestsAsync(status, type, page, pageSize, ct);
        return Ok(new { items, total });
    }

    [HttpPost("requests/{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] ReviewLocationRequestDto? review, CancellationToken ct)
        => Ok(await _admin.ApproveAsync(id, AdminId(), review ?? Empty, ct));

    [HttpPost("requests/{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, [FromBody] ReviewLocationRequestDto? review, CancellationToken ct)
        => Ok(await _admin.RejectAsync(id, AdminId(), review ?? Empty, ct));

    [HttpPost("requests/{id:guid}/needs-correction")]
    public async Task<IActionResult> NeedsCorrection(Guid id, [FromBody] ReviewLocationRequestDto? review, CancellationToken ct)
        => Ok(await _admin.NeedsCorrectionAsync(id, AdminId(), review ?? Empty, ct));

    [HttpPost("requests/{id:guid}/duplicate")]
    public async Task<IActionResult> Duplicate(Guid id, [FromBody] ReviewLocationRequestDto? review, CancellationToken ct)
        => Ok(await _admin.MarkDuplicateAsync(id, AdminId(), review ?? Empty, ct));

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? parentId, [FromQuery] string? type, [FromQuery] string? q, [FromQuery] string? approval,
        [FromQuery] bool includeArchived = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var (items, total) = await _admin.ListAsync(parentId, type, q, approval, includeArchived, page, pageSize, ct);
        return Ok(new { items, total });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct) => Ok(await _admin.GetAsync(id, ct));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateLocationDto dto, CancellationToken ct) => Ok(await _admin.CreateAsync(AdminId(), dto, ct));

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateLocationDto dto, CancellationToken ct) => Ok(await _admin.UpdateAsync(AdminId(), id, dto, ct));

    [HttpPost("{id:int}/activate")]
    public async Task<IActionResult> Activate(int id, [FromBody] ReasonDto? body, CancellationToken ct) => Ok(await _admin.SetActiveAsync(AdminId(), id, true, body?.Reason, ct));

    [HttpPost("{id:int}/deactivate")]
    public async Task<IActionResult> Deactivate(int id, [FromBody] ReasonDto? body, CancellationToken ct) => Ok(await _admin.SetActiveAsync(AdminId(), id, false, body?.Reason, ct));

    [HttpPost("{id:int}/archive")]
    public async Task<IActionResult> Archive(int id, [FromBody] ReasonDto? body, CancellationToken ct) => Ok(await _admin.SetArchivedAsync(AdminId(), id, true, body?.Reason, ct));

    [HttpPost("{id:int}/restore")]
    public async Task<IActionResult> Restore(int id, [FromBody] ReasonDto? body, CancellationToken ct) => Ok(await _admin.SetArchivedAsync(AdminId(), id, false, body?.Reason, ct));

    [HttpPost("{id:int}/aliases")]
    public async Task<IActionResult> AddAlias(int id, [FromBody] AddAliasDto dto, CancellationToken ct) => Ok(await _admin.AddAliasAsync(AdminId(), id, dto, ct));

    [HttpDelete("{id:int}/aliases")]
    public async Task<IActionResult> RemoveAlias(int id, [FromQuery] string name, CancellationToken ct) => Ok(await _admin.RemoveAliasAsync(AdminId(), id, name, ct));

    [HttpPost("merge")]
    public async Task<IActionResult> Merge([FromBody] MergeLocationsDto dto, CancellationToken ct) => Ok(await _admin.MergeAsync(AdminId(), dto, ct));

    [HttpGet("changes")]
    public async Task<IActionResult> Changes([FromQuery] int? locationId, [FromQuery] int take = 100, CancellationToken ct = default)
        => Ok(await _admin.GetChangesAsync(locationId, take, ct));

    [HttpGet("policy")]
    public async Task<IActionResult> GetPolicy(CancellationToken ct) => Ok(await _admin.GetPolicyAsync(ct));

    [HttpPut("policy")]
    public async Task<IActionResult> UpdatePolicy([FromBody] UpdateLocationPolicyDto dto, CancellationToken ct) => Ok(await _admin.UpdatePolicyAsync(AdminId(), dto, ct));

    /// <summary>Dry run with <c>dryRun: true</c> (validates and reports, writes nothing); otherwise stages the rows as pending until committed.</summary>
    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] ImportLocationsDto dto, CancellationToken ct) => Ok(await _admin.ImportAsync(AdminId(), dto, ct));

    [HttpPost("import/{batchId:guid}/commit")]
    public async Task<IActionResult> CommitImport(Guid batchId, CancellationToken ct) => Ok(new { committed = await _admin.CommitImportAsync(AdminId(), batchId, ct) });

    [HttpPost("import/{batchId:guid}/rollback")]
    public async Task<IActionResult> RollbackImport(Guid batchId, CancellationToken ct) => Ok(new { rolledBack = await _admin.RollbackImportAsync(AdminId(), batchId, ct) });

    /// <summary>Re-runs the (idempotent) mirror of the original lookup tables into the catalog and returns the counts.</summary>
    [HttpPost("sync")]
    public async Task<IActionResult> Sync(CancellationToken ct) => Ok(await _sync.SyncAllAsync(ct));

    private static new readonly ReviewLocationRequestDto Empty = new(null, null, null, null, null);

    private Guid AdminId() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id)
        ? id
        : throw new UnauthorizedAccessException();
}

public sealed record ReasonDto(string? Reason);
