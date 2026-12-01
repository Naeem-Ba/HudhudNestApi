using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.Services;

/// <summary>
/// Audit D-02: an ownership document is stored privately, so the URL kept with it opens nothing on its own. Whoever
/// may see it (an administrator, or the office that owns the project) gets a fresh signed link, valid for minutes,
/// each time the list is read. A store without private delivery leaves the stored URL as it was.
/// </summary>
public static class InvestmentDocumentLinks
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public static async Task<IReadOnlyList<InvestmentDocumentDto>> WithSignedPrivateLinksAsync(
        IReadOnlyList<InvestmentDocumentDto> documents,
        Guid projectId,
        IInvestmentDocumentRepository repository,
        IMediaStorageService storage,
        CancellationToken ct)
    {
        if (!documents.Any(d => d.DocumentType == InvestmentDocumentType.OwnershipDocument))
            return documents;

        var keys = await repository.GetOwnershipStorageKeysAsync(projectId, ct);
        return documents
            .Select(d =>
            {
                if (d.DocumentType != InvestmentDocumentType.OwnershipDocument)
                    return d;
                keys.TryGetValue(d.Id, out var key);
                var signed = storage.CreatePrivateDownloadUrl(d.Url, key, Lifetime);
                return signed is null ? d : d with { Url = signed };
            })
            .ToList();
    }
}
