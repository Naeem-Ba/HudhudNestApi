using HudhudNestApi.Domain.Valuation.Enums;

namespace HudhudNestApi.Application.Valuation.DTOs;

/// <summary>
/// Legacy response shape of the removed comparable-listings fast path, kept so app versions released before
/// <see cref="CreateValuationInquiryResultDto.Estimate"/> still render. Filled only by projecting that estimate
/// (see CreateValuationInquiryCommandHandler.ToLegacyFastPath); nothing computes it on its own any more.
/// </summary>
public sealed class ComparableListingsResult
{
    public Guid InquiryId { get; set; }

    /// <summary>Estimate.Available.</summary>
    public bool HasComparableListings { get; set; }

    /// <summary>Estimate.SampleCount.</summary>
    public int ComparableCount { get; set; }

    public decimal? MinPrice { get; set; }

    public decimal? MaxPrice { get; set; }

    public decimal? AveragePrice { get; set; }

    public decimal? MedianPrice { get; set; }

    public bool IsPreliminary { get; set; }

    /// <summary>Same as CreateValuationInquiryResultDto.RequiresOfficeValuation.</summary>
    public bool RequiresOfficeValuation { get; set; }

    /// <summary>District when the estimate came from the inquiry's district, otherwise Governorate.</summary>
    public ValuationMatchLevel MatchLevel { get; set; }

    /// <summary>The estimate's currency code, so an old app that shows this line at least names the currency.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Always null: old apps showed server text here in Arabic for every language.</summary>
    public string? Disclaimer { get; set; }

    /// <summary>Always null, for the same reason.</summary>
    public string? Message { get; set; }
}
