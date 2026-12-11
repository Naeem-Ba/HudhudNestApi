using System.Security.Cryptography;
using System.Text;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Application.Marketing.HomeCards;

/// <summary>
/// Fills the languages an administrator marked "translate automatically" from the Arabic text, at SAVE time (never on the way
/// out to a visitor): the stored result is what visitors get, it can be read and edited in the dashboard, and an unchanged
/// Arabic source is never sent to the provider again. Any problem is reported as a stable code per language and nothing is
/// saved: TRANSLATION_NEEDS_ARABIC, TRANSLATION_UNAVAILABLE:xx (no provider configured), TRANSLATION_FAILED:xx,
/// TRANSLATION_TOO_LONG:xx (a translated text is longer than the card allows: shorten the Arabic text or write that language by hand),
/// TRANSLATION_QUOTA:xx (the monthly character budget shared with listing translation has no room left: nothing was sent).
/// Every provider call here is paid from that same budget (ListingTranslation:MonthlyCharacterLimit) BEFORE it is made.
/// </summary>
public interface IHomeCardAutoTranslator
{
    Task<IReadOnlyList<HomeCardTranslation>> BuildAsync(
        IReadOnlyList<HomeCardTranslationDto> requested,
        IReadOnlyCollection<HomeCardTranslation> existing,
        CancellationToken ct);
}

public sealed class HomeCardAutoTranslator : IHomeCardAutoTranslator
{
    private readonly ITranslationProvider _provider;
    private readonly ILogger<HomeCardAutoTranslator> _logger;
    private readonly IListingTranslationStore _budget;
    private readonly IOptionsMonitor<ListingTranslationOptions> _options;
    private readonly TimeProvider _time;

    public HomeCardAutoTranslator(
        ITranslationProvider provider, ILogger<HomeCardAutoTranslator> logger,
        IListingTranslationStore budget, IOptionsMonitor<ListingTranslationOptions> options, TimeProvider? time = null)
    {
        _provider = provider;
        _logger = logger;
        _budget = budget;
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    public static string SourceHashOf(string title, string description, string? cta)
    {
        var text = $"{title.Trim()}\n{description.Trim()}\n{(cta ?? string.Empty).Trim()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    public async Task<IReadOnlyList<HomeCardTranslation>> BuildAsync(
        IReadOnlyList<HomeCardTranslationDto> requested,
        IReadOnlyCollection<HomeCardTranslation> existing,
        CancellationToken ct)
    {
        var result = new List<HomeCardTranslation>();
        var auto = requested.Where(t => t.IsAuto && t.Language != "ar").ToList();

        // Arabic and hand-written languages are stored exactly as sent. ("ar" can never be automatic: it is the source.)
        foreach (var t in requested.Where(t => !auto.Contains(t)))
            result.Add(HomeCardTranslation.Create(t.Language, t.Title, t.Description, t.CtaLabel));

        if (auto.Count == 0)
            return result;

        var ar = requested.FirstOrDefault(t => t.Language == "ar");
        if (ar is null || string.IsNullOrWhiteSpace(ar.Title) || string.IsNullOrWhiteSpace(ar.Description))
            throw Fail(auto.Select(_ => "TRANSLATION_NEEDS_ARABIC").Distinct());

        var hash = SourceHashOf(ar.Title, ar.Description, ar.CtaLabel);
        var hasCta = !string.IsNullOrWhiteSpace(ar.CtaLabel);
        var problems = new List<string>();

        foreach (var t in auto.OrderBy(t => t.Language, StringComparer.Ordinal))
        {
            var kept = existing.FirstOrDefault(e => e.Language == t.Language);
            // Same Arabic source as the last translation: keep it (no provider call, no cost).
            if (kept is { IsAutoTranslated: true } && kept.SourceHash == hash
                && !string.IsNullOrWhiteSpace(kept.Title) && !string.IsNullOrWhiteSpace(kept.Description)
                && (!hasCta || !string.IsNullOrWhiteSpace(kept.CtaLabel)))
            {
                result.Add(HomeCardTranslation.Create(kept.Language, kept.Title, kept.Description, kept.CtaLabel, true, hash));
                continue;
            }

            if (!_provider.IsAvailable)
            {
                problems.Add($"TRANSLATION_UNAVAILABLE:{t.Language}");
                continue;
            }

            var texts = hasCta ? new[] { ar.Title.Trim(), ar.Description.Trim(), ar.CtaLabel!.Trim() } : [ar.Title.Trim(), ar.Description.Trim()];

            // Same monthly budget as listing translation: reserved before the call, never after. Nothing is sent when it is spent.
            var now = _time.GetUtcNow().UtcDateTime;
            var reserved = await _budget.TryReserveBudgetAsync(
                now.ToString("yyyy-MM"), texts.Sum(x => (long)x.Length), _options.CurrentValue.MonthlyCharacterLimit, now, ct);
            if (!reserved)
            {
                _logger.LogWarning("Home card translation to {Language} was not sent: the monthly character budget is spent.", t.Language);
                problems.Add($"TRANSLATION_QUOTA:{t.Language}");
                continue;
            }

            TranslationBatchResult outcome;
            try
            {
                outcome = await _provider.TranslateAsync(texts, "ar", t.Language, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The text and the key are never logged.
                _logger.LogWarning(ex, "Home card translation to {Language} failed.", t.Language);
                problems.Add($"TRANSLATION_FAILED:{t.Language}");
                continue;
            }

            if (outcome.Items is null || outcome.Items.Count != texts.Length || outcome.Items.Any(i => string.IsNullOrWhiteSpace(i.Text)))
            {
                _logger.LogWarning("Home card translation to {Language} was not delivered ({Kind}).", t.Language, outcome.Failure);
                problems.Add($"TRANSLATION_FAILED:{t.Language}");
                continue;
            }

            var title = outcome.Items[0].Text.Trim();
            var description = outcome.Items[1].Text.Trim();
            var cta = hasCta ? outcome.Items[2].Text.Trim() : null;
            if (title.Length > HomeCard.TitleMaxLength || description.Length > HomeCard.DescriptionMaxLength || (cta?.Length ?? 0) > HomeCard.CtaMaxLength)
            {
                problems.Add($"TRANSLATION_TOO_LONG:{t.Language}");
                continue;
            }

            result.Add(HomeCardTranslation.Create(t.Language, title, description, cta, true, hash));
        }

        if (problems.Count > 0)
            throw Fail(problems);

        return result;
    }

    private static Exception Fail(IEnumerable<string> codes)
        => new ValidationException(codes.Select(code => new ValidationFailure("translations", code) { ErrorCode = code }));
}
