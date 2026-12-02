using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Domain.Investments.Entities;

namespace HudhudNestApi.Application.Investments.Interfaces;

public interface IInvestmentDocumentRepository
{
    Task<InvestmentDocument?> GetByIdAsync(Guid id, CancellationToken ct = default);
    void Add(InvestmentDocument document);

    /// <summary>Only IsPublic documents — what a non-admin caller may ever see.</summary>
    Task<IReadOnlyList<InvestmentDocumentDto>> GetPublicDocumentsAsync(Guid investmentProjectId, CancellationToken ct = default);

    Task<IReadOnlyList<InvestmentDocumentDto>> GetAllDocumentsForAdminAsync(Guid investmentProjectId, CancellationToken ct = default);

    /// <summary>Whether the project still has an ownership/authorisation document attached (removed ones do not count).</summary>
    Task<bool> HasOwnershipDocumentAsync(Guid investmentProjectId, CancellationToken ct = default);

    /// <summary>Storage keys of the project's private ownership documents, by document id: what a signed download
    /// link is made from. Never part of any DTO.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetOwnershipStorageKeysAsync(Guid investmentProjectId, CancellationToken ct = default);

    Task<int> CountPublicAsync(Guid investmentProjectId, CancellationToken ct = default);
}
