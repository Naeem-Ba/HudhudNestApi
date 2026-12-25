using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Services.Interfaces;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Domain.Services;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;

namespace HudhudNestApi.Application.Services.ProviderOnboarding;

public sealed record ServiceProviderGrant(
    Guid ActorId, IReadOnlyList<ServiceCategory> Categories, IReadOnlyList<int> GovernorateIds,
    string? DisplayName, ServiceProviderVerificationLevel? VerificationLevel, string? Note);

public sealed record ServiceProviderApprovalResult(ServiceProvider Provider, bool Created, ServiceProviderStatus? PreviousStatus);

/// <summary>
/// What approving an application means, whoever approves it: create the profile or link the applicant's existing one,
/// grant no more than was asked for, and write the timeline. Changes tracked objects only; the caller owns the
/// transaction, the lock and the save.
/// </summary>
public sealed class ServiceProviderApproval
{
    private readonly IServiceProviderRepository _providers;
    private readonly IServiceProviderEventRepository _events;
    private readonly IUserAccountRepository _users;
    private readonly IGovernorateLookup _governorates;

    public ServiceProviderApproval(
        IServiceProviderRepository providers, IServiceProviderEventRepository events,
        IUserAccountRepository users, IGovernorateLookup governorates)
    {
        _providers = providers;
        _events = events;
        _users = users;
        _governorates = governorates;
    }

    public async Task<ServiceProviderApprovalResult> ApplyAsync(
        ServiceProviderApplication application, ServiceProviderGrant grant, DateTime now, CancellationToken ct)
    {
        if (!application.IsOpen)
            throw new ConflictException($"لا يمكن اعتماد طلب حالته {application.Status}.");

        var requestedCategories = ServiceCategorySet.FromNames(application.RequestedCategories);
        var outsideCategories = grant.Categories.Distinct().Except(requestedCategories).ToList();
        if (outsideCategories.Count > 0)
            throw new ConflictException(
                "يمكن اعتماد الفئات التي طلبها مقدّم الطلب فقط. أضف فئات أخرى لاحقًا من ملف المزوّد.");

        var outsideGovernorates = grant.GovernorateIds.Distinct().Except(application.RequestedGovernorateIds).ToList();
        if (outsideGovernorates.Count > 0)
            throw new ConflictException(
                "يمكن اعتماد المحافظات التي طلبها مقدّم الطلب فقط. وسّع التغطية لاحقًا من ملف المزوّد.");

        await ProviderOnboardingRules.EnsureKnownGovernoratesAsync(_governorates, grant.GovernorateIds.ToArray(), ct);

        var account = await _users.GetByIdAsync(application.ApplicantUserId, ct);
        if (account is null || account.IsDeleted || account.DeletionRequestedAt is not null)
            throw new ConflictException("حساب مقدّم الطلب محذوف أو قيد الحذف، فلا يمكن ربط ملف مزوّد به.");

        var displayName = string.IsNullOrWhiteSpace(grant.DisplayName) ? application.DisplayName : grant.DisplayName.Trim();

        var provider = await _providers.GetByUserIdAsync(application.ApplicantUserId, ct);
        var created = provider is null;
        if (provider is null)
        {
            provider = ServiceProvider.Create(
                application.ApplicantUserId, agencyId: null, displayName, bio: null,
                application.ContactEmail, application.ContactPhone, now);
            provider.CreatedByUserId = grant.ActorId;
            await _providers.AddAsync(provider, ct);
        }
        else if (provider.Status == ServiceProviderStatus.Active)
        {
            throw new ConflictException("لمقدّم الطلب ملف مزوّد نشط بالفعل. عدّل فئاته ومناطقه من ملف المزوّد.");
        }

        var previousStatus = created ? (ServiceProviderStatus?)null : provider.Status;
        provider.SetApprovedScope(grant.Categories, grant.GovernorateIds, now);
        provider.ActivateByApproval(now);
        if (application.HeadquartersGovernorateId is { } headquarters)
            provider.SetHeadquarters(headquarters, now);
        if (grant.VerificationLevel is { } level)
            provider.SetVerificationLevel(level, now);
        provider.UpdatedByUserId = grant.ActorId;

        application.Approve(provider.Id, grant.ActorId, now);
        application.UpdatedByUserId = grant.ActorId;

        var scope = ProviderAdminAudit.DescribeScope(grant.Categories, grant.GovernorateIds);
        await _events.AddAsync(ServiceProviderEvent.Record(
            application.Id, provider.Id, grant.ActorId, ServiceProviderEventType.ApplicationApproved,
            grant.Note, isInternal: false, now), ct);
        await _events.AddAsync(ServiceProviderEvent.Record(
            application.Id, provider.Id, grant.ActorId,
            created ? ServiceProviderEventType.ProviderCreated : ServiceProviderEventType.ProviderLinked,
            scope, isInternal: true, now), ct);

        return new ServiceProviderApprovalResult(provider, created, previousStatus);
    }
}
