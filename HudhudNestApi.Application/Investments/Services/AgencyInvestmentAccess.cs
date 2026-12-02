using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.Services;

/// <summary>The member of an office acting on its investment projects. <see cref="IsOwner"/> is true for the one
/// account that owns the office (audit D-02: only the owner may send a project for review).</summary>
public sealed record AgencyActor(Agency Agency, Guid UserId, bool IsOwner);

/// <summary>
/// Audit 2026-12-01, D-02. Who may touch an office's investment projects, decided in one place: a member of an active
/// office, on the projects that office offers, and only while a project is still the office's to edit (a draft, or
/// returned by the administrator). Membership is read from the database, never from role claims in the access token,
/// which lag behind a membership change (same reasoning as the offices routes).
/// </summary>
public sealed class AgencyInvestmentAccess
{
    public const string MembershipRequiredCode = "AGENCY_MEMBERSHIP_REQUIRED";
    public const string OwnerRequiredCode = "AGENCY_OWNER_REQUIRED";

    private readonly IAgencyRepository _agencies;
    private readonly IInvestmentProjectRepository _projects;

    public AgencyInvestmentAccess(IAgencyRepository agencies, IInvestmentProjectRepository projects)
    {
        _agencies = agencies;
        _projects = projects;
    }

    public async Task<AgencyActor> ResolveAsync(Guid userId, bool requireOwner, CancellationToken ct)
    {
        var user = await _agencies.GetUserAccountAsync(userId, ct);
        if (user?.AgencyId is not { } agencyId)
            throw new ForbiddenException("هذه الصفحة لأعضاء المكاتب العقارية فقط.", MembershipRequiredCode);

        var agency = await _agencies.GetByIdAsync(agencyId, ct);
        if (agency is null || agency.IsDeleted)
            throw new ForbiddenException("هذه الصفحة لأعضاء المكاتب العقارية فقط.", MembershipRequiredCode);

        if (!agency.IsActive)
            throw new ConflictException("المكتب معطّل حاليًا.");

        var isOwner = agency.OwnerUserId == userId;
        if (requireOwner && !isOwner)
            throw new ForbiddenException("هذا الإجراء لمالك المكتب وحده.", OwnerRequiredCode);

        return new AgencyActor(agency, userId, isOwner);
    }

    /// <summary>The project, when this office is its offering party. Anything else is a 404, so one office cannot
    /// learn that another office's project exists.</summary>
    public async Task<InvestmentProject> LoadProjectAsync(AgencyActor actor, Guid projectId, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(projectId, ct);
        if (project is null || project.OfferingAgencyId != actor.Agency.Id)
            throw new NotFoundException($"Investment project {projectId} was not found.");
        return project;
    }

    public static bool CanEdit(InvestmentProject project) =>
        project.Status is InvestmentProjectStatus.Draft or InvestmentProjectStatus.Rejected;

    public async Task<InvestmentProject> LoadEditableProjectAsync(AgencyActor actor, Guid projectId, CancellationToken ct)
    {
        var project = await LoadProjectAsync(actor, projectId, ct);
        if (!CanEdit(project))
            throw new ConflictException("المشروع عند الإدارة الآن؛ لا يمكن تعديله إلا إذا أُعيد إليكم.");
        return project;
    }

    public static bool IsVerified(Agency agency) => agency.VerificationStatus == AgencyVerificationStatus.Verified;
}
