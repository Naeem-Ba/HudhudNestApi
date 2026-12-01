namespace HudhudNestApi.Domain.Investments.Enums;

public enum InvestmentDocumentType
{
    ProjectPlan = 0,
    FinancialStatement = 1,
    Valuation = 2,
    LegalDocument = 3,
    Permit = 4,
    Prospectus = 5,
    Other = 6,

    /// <summary>Deed, title extract or the owner's authorisation to the office (audit D-02). Stored only in private
    /// storage and never public: an administrator opens it through a short-lived signed link to verify ownership.</summary>
    OwnershipDocument = 7,
}
