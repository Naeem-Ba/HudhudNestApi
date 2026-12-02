using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Investments.Entities;

namespace HudhudNestApi.Application.Investments.Services;

/// <summary>
/// Audit 2026-12-01, D-02/D-03. Two rules every approval, scheduling and publication of an investment project goes
/// through, kept in one place so they cannot drift apart:
///
/// 1. Separation of duties: whoever created a project may not approve or publish it, nor verify its ownership.
///    A system caller (the scheduled publisher) passes no actor and is not subject to this.
/// 2. The offering office must be administratively verified (the offices directory's own state, never a copy of it)
///    and, to approve, an administrator must have verified the project's ownership.
/// </summary>
public static class InvestmentOfferingGate
{
    public const string SeparationOfDutiesCode = "INVESTMENT_SEPARATION_OF_DUTIES";

    public static void EnsureActorIsNotCreator(InvestmentProject project, Guid? actorUserId, string actionAr)
    {
        if (actorUserId is { } actor && actor == project.CreatorUserId)
        {
            throw new ForbiddenException(
                $"لا يمكنك {actionAr} مشروعًا أنشأته أنت؛ يلزم مسؤول آخر (فصل المهام).",
                SeparationOfDutiesCode);
        }
    }

    /// <summary>Approval: an office must be named, verified and active, and the ownership verified.</summary>
    public static async Task EnsureReadyToApproveAsync(
        InvestmentProject project, IAgencyRepository agencies, CancellationToken ct)
    {
        if (project.OfferingAgencyId is null)
            throw new ConflictException("حدّد الجهة العارضة (المكتب) قبل اعتماد المشروع.");

        await EnsureOfficeVerifiedAsync(project.OfferingAgencyId.Value, agencies, ct);

        if (!project.IsOwnershipVerified)
            throw new ConflictException("وثّق ملكية العقار أو تفويض المكتب قبل اعتماد المشروع.");
    }

    /// <summary>Scheduling and publishing: a project that names an office needs that office still verified (it may
    /// have been revoked since approval). A project from before the offering party existed has none to check.</summary>
    public static async Task EnsureOfficeStillVerifiedAsync(
        InvestmentProject project, IAgencyRepository agencies, CancellationToken ct)
    {
        if (project.OfferingAgencyId is { } agencyId)
            await EnsureOfficeVerifiedAsync(agencyId, agencies, ct);
    }

    private static async Task EnsureOfficeVerifiedAsync(Guid agencyId, IAgencyRepository agencies, CancellationToken ct)
    {
        var agency = await agencies.GetByIdAsync(agencyId, ct)
            ?? throw new ConflictException("الجهة العارضة لم تعد موجودة.");

        if (!agency.IsActive)
            throw new ConflictException("الجهة العارضة معطّلة.");

        if (agency.VerificationStatus != AgencyVerificationStatus.Verified)
            throw new ConflictException("الجهة العارضة غير موثّقة إداريًا؛ وثّق المكتب أولًا من دليل المكاتب.");
    }
}
