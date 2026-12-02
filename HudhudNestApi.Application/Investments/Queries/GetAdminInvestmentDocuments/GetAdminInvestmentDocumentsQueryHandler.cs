using MediatR;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;

namespace HudhudNestApi.Application.Investments.Queries.GetAdminInvestmentDocuments;

public sealed class GetAdminInvestmentDocumentsQueryHandler
    : IRequestHandler<GetAdminInvestmentDocumentsQuery, IReadOnlyList<InvestmentDocumentDto>>
{
    private readonly IInvestmentDocumentRepository _documents;
    private readonly IMediaStorageService _storage;

    public GetAdminInvestmentDocumentsQueryHandler(IInvestmentDocumentRepository documents, IMediaStorageService storage)
    {
        _documents = documents;
        _storage = storage;
    }

    public async Task<IReadOnlyList<InvestmentDocumentDto>> Handle(GetAdminInvestmentDocumentsQuery request, CancellationToken ct)
    {
        var documents = await _documents.GetAllDocumentsForAdminAsync(request.InvestmentProjectId, ct);
        // An ownership document is private: the administrator gets a short-lived signed link, not a stored URL.
        return await InvestmentDocumentLinks.WithSignedPrivateLinksAsync(
            documents, request.InvestmentProjectId, _documents, _storage, ct);
    }
}
