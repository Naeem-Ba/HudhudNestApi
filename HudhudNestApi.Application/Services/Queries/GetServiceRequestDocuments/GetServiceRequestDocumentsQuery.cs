using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Services.DTOs;
using HudhudNestApi.Application.Services.Interfaces;
using HudhudNestApi.Application.Services.Mapping;

namespace HudhudNestApi.Application.Services.Queries.GetServiceRequestDocuments;

public sealed record GetServiceRequestDocumentsQuery(
    Guid ServiceRequestId,
    Guid ActorUserId,
    bool IsAdmin) : IRequest<IReadOnlyList<ServiceRequestDocumentDto>>;

public sealed class GetServiceRequestDocumentsQueryHandler
    : IRequestHandler<GetServiceRequestDocumentsQuery, IReadOnlyList<ServiceRequestDocumentDto>>
{
    private readonly IServiceRequestRepository _requests;
    private readonly IServiceProviderRepository _providers;
    private readonly IServiceRequestDocumentRepository _documents;
    private readonly IMediaStorageService? _storage;

    public GetServiceRequestDocumentsQueryHandler(
        IServiceRequestRepository requests,
        IServiceProviderRepository providers,
        IServiceRequestDocumentRepository documents,
        IMediaStorageService? storage = null)
    {
        _requests = requests;
        _providers = providers;
        _documents = documents;
        _storage = storage;
    }

    public async Task<IReadOnlyList<ServiceRequestDocumentDto>> Handle(
        GetServiceRequestDocumentsQuery request, CancellationToken ct)
    {
        var serviceRequest = await _requests.GetByIdAsync(request.ServiceRequestId, ct)
            ?? throw new NotFoundException("طلب الخدمة غير موجود.");

        if (!request.IsAdmin && serviceRequest.RequesterId != request.ActorUserId)
        {
            var provider = await _providers.GetByIdAsync(serviceRequest.ServiceProviderId, ct);
            if (provider is null || provider.UserId != request.ActorUserId)
                throw new ForbiddenException("لا يمكنك عرض مستندات طلب خدمة لا يخصّك.");
        }

        var documents = await _documents.GetByServiceRequestIdAsync(serviceRequest.Id, ct);
        return documents
            .OrderBy(d => d.CreatedAt)
            // A private file gets a fresh signed URL each time access was checked (HN-04); an older public
            // upload keeps its stored URL.
            .Select(d => ServiceMapper.ToDto(
                d,
                _storage?.CreatePrivateDownloadUrl(d.FileUrl, d.FilePublicId, ServiceDocumentAccess.DownloadUrlLifetime)))
            .ToList()
            .AsReadOnly();
    }
}
