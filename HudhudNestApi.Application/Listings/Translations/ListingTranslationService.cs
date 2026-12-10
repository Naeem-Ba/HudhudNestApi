using System.Diagnostics;
using HudhudNestApi.Application.Listings.Translations.Quality;
using HudhudNestApi.Domain.Listings.Translations;
using HudhudNestApi.Domain.Users.Constants;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HudhudNestApi.Application.Listings.Translations;

public interface IListingTranslationService
{
    /// <summary>
    /// Returns the listing's title/description in <paramref name="targetLanguage"/> ("ar", "de", "en", "tr"), creating
    /// the translation if it is missing. Null when the listing does not exist or is not publicly viewable.
    /// Never throws for provider or translation-store trouble: the client falls back to the original.
    /// </summary>
    Task<ListingTranslationDto?> EnsureAsync(ListingRef listing, string targetLanguage, CancellationToken ct);

    /// <summary>
    /// Returns the titles of several listings (the ones a visitor sees on the home page or in a result list) in
    /// <paramref name="targetLanguage"/>, translating the missing ones with one provider call per source language
    /// and storing them for every later visitor. Listings that do not exist or are not publicly viewable are
    /// reported as unavailable and never translated. Never throws for provider or store trouble.
    /// </summary>
    Task<ListingTitleTranslationsDto> EnsureTitlesAsync(IReadOnlyList<ListingRef> listings, string targetLanguage, CancellationToken ct);
}

public sealed class ListingTranslationService : IListingTranslationService
{
    private readonly IListingTranslationStore _store;
    private readonly ITranslationProvider _provider;
    private readonly IOptionsMonitor<ListingTranslationOptions> _options;
    private readonly ILogger<ListingTranslationService> _logger;
    private readonly IOptionsMonitor<TranslationQualityOptions>? _quality;
    private readonly TranslationQualityInspector? _inspector;
    private readonly TimeProvider _time;

    public ListingTranslationService(
        IListingTranslationStore store,
        ITranslationProvider provider,
        IOptionsMonitor<ListingTranslationOptions> options,
        ILogger<ListingTranslationService> logger,
        IOptionsMonitor<TranslationQualityOptions>? quality = null,
        TranslationQualityInspector? inspector = null,
        TimeProvider? time = null)
    {
        _store = store;
        _provider = provider;
        _options = options;
        _logger = logger;
        _quality = quality;
        _inspector = inspector;
        _time = time ?? TimeProvider.System;
    }

    private sealed class Work
    {
        public ListingRef Listing;
        public ListingTranslationField Field;
        public string Text = string.Empty;
        public string Hash = string.Empty;
        public string? SourceHint;          // "ar" | "de" | "en" | "tr" | null (Latin, provider decides)
        public ListingTranslationFieldDto Result = new();
        public TranslationClaim? Claim;
    }

    public async Task<ListingTranslationDto?> EnsureAsync(ListingRef listing, string targetLanguage, CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var target = SupportedPreferences.NormalizeLanguage(targetLanguage)
            ?? throw new ArgumentException("Unsupported language.", nameof(targetLanguage));
        var dto = new ListingTranslationDto { TargetLanguage = target };

        if (!options.Enabled)
        {
            dto.Status = "unavailable";
            dto.Reason = "disabled";
            ListingTranslationTelemetry.Outcome("disabled", target);
            return dto;
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var source = await _store.GetPubliclyViewableTextAsync(listing, now, ct);
        if (source is null) return null;

        IReadOnlyList<StoredListingTranslation> stored;
        try
        {
            stored = await _store.GetAsync(listing, target, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The listing itself is fine; only the translation store is not. Report "unavailable" so the page keeps the original.
            _logger.LogError("Reading stored listing translations failed ({ExceptionType}). Listing {ListingId} ({Kind}).", ex.GetType().Name, listing.Id, listing.Kind);
            ListingTranslationTelemetry.Outcome("store_error", target);
            dto.Status = "unavailable";
            dto.Reason = "store_error";
            return dto;
        }

        var pendingWork = new List<Work>();

        Resolve(ListingTranslationField.Title, source.Title, dto.Title);
        Resolve(ListingTranslationField.Description, source.Description, dto.Description);
        Resolve(ListingTranslationField.Street, source.Street, dto.Street);

        if (pendingWork.Count > 0)
        {
            if (!options.CreationEnabled || !_provider.IsAvailable)
            {
                foreach (var w in pendingWork) Unavailable(w.Result, "disabled", target);
            }
            else
            {
                try
                {
                    await TranslateAsync(target, pendingWork, options, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A claim that was won but not finished expires on its own lease and is retried by a later request.
                    _logger.LogError("Listing translation failed unexpectedly ({ExceptionType}). Listing {ListingId} ({Kind}).", ex.GetType().Name, listing.Id, listing.Kind);
                    foreach (var w in pendingWork.Where(w => w.Result.State is "empty" or "pending"))
                        Unavailable(w.Result, "store_error", target);
                }
            }
        }

        Summarise(dto);

        // Quality guardian, LOG-ONLY (off by default): judges what the visitor is about to see. Changes nothing in the answer.
        if (_quality?.CurrentValue.Enabled == true)
        {
            foreach (var (field, text, result) in new[]
                     {
                         (ListingTranslationField.Title, source.Title, dto.Title),
                         (ListingTranslationField.Description, source.Description, dto.Description),
                         (ListingTranslationField.Street, source.Street, dto.Street)
                     })
            {
                var work = pendingWork.FirstOrDefault(w => w.Field == field);
                await ObserveQualityAsync(listing, field, result, text, stored.FirstOrDefault(r => r.Field == field), work, target);
            }
        }

        return dto;

        void Resolve(ListingTranslationField field, string text, ListingTranslationFieldDto result)
        {
            var work = ResolveField(listing, field, text, stored.FirstOrDefault(r => r.Field == field), target, options, now, result);
            if (work is not null) pendingWork.Add(work);
        }
    }

    public async Task<ListingTitleTranslationsDto> EnsureTitlesAsync(
        IReadOnlyList<ListingRef> listings, string targetLanguage, CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var target = SupportedPreferences.NormalizeLanguage(targetLanguage)
            ?? throw new ArgumentException("Unsupported language.", nameof(targetLanguage));
        var refs = listings.Distinct().Take(Math.Max(1, options.MaxTitlesPerRequest)).ToList();
        var results = refs.ToDictionary(r => r, _ => new ListingTranslationFieldDto());
        var dto = new ListingTitleTranslationsDto { TargetLanguage = target };

        if (!options.Enabled || !options.TitleBatchEnabled)
        {
            foreach (var r in refs) Unavailable(results[r], "disabled", target);
            return Finish();
        }

        var now = _time.GetUtcNow().UtcDateTime;
        IReadOnlyDictionary<ListingRef, string> titles;
        IReadOnlyDictionary<ListingRef, StoredListingTranslation> stored;
        try
        {
            titles = await _store.GetPubliclyViewableTitlesAsync(refs, now, ct);
            stored = await _store.GetTitleTranslationsAsync(refs, target, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Reading listing titles/translations failed ({ExceptionType}).", ex.GetType().Name);
            ListingTranslationTelemetry.Outcome("store_error", target);
            foreach (var r in refs) { results[r].State = "unavailable"; results[r].Reason = "store_error"; }
            return Finish();
        }

        var pendingWork = new List<Work>();
        foreach (var r in refs)
        {
            if (!titles.TryGetValue(r, out var title))
            {
                // Missing, deleted, unpublished or taken down: indistinguishable on purpose, and never translated.
                results[r].State = "unavailable";
                results[r].Reason = "not_found";
                continue;
            }

            stored.TryGetValue(r, out var row);
            var work = ResolveField(r, ListingTranslationField.Title, title, row, target, options, now, results[r]);
            if (work is not null) pendingWork.Add(work);
        }

        if (pendingWork.Count > 0)
        {
            if (!options.CreationEnabled || !_provider.IsAvailable)
            {
                foreach (var w in pendingWork) Unavailable(w.Result, "disabled", target);
            }
            else
            {
                try
                {
                    pendingWork = await ApplyTitleBudgetAsync(pendingWork, target, options, now, ct);
                    if (pendingWork.Count > 0) await TranslateAsync(target, pendingWork, options, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError("Listing title translation failed unexpectedly ({ExceptionType}).", ex.GetType().Name);
                    foreach (var w in pendingWork.Where(w => w.Result.State is "empty" or "pending"))
                        Unavailable(w.Result, "store_error", target);
                }
            }
        }

        // Quality guardian, LOG-ONLY (off by default): judges the title the visitor is about to see. Changes nothing in the answer.
        if (_quality?.CurrentValue.Enabled == true)
        {
            foreach (var r in refs)
            {
                if (!titles.TryGetValue(r, out var title)) continue;
                stored.TryGetValue(r, out var row);
                await ObserveQualityAsync(r, ListingTranslationField.Title, results[r], title, row, pendingWork.FirstOrDefault(w => w.Listing == r), target);
            }
        }

        return Finish();

        ListingTitleTranslationsDto Finish()
        {
            foreach (var r in refs)
            {
                var f = results[r];
                dto.Items.Add(new ListingTitleTranslationItemDto
                {
                    Kind = r.Kind == ListingTranslationSubject.ShortStay ? "short-stay" : "property",
                    Id = r.Id,
                    State = f.State == "empty" ? "unavailable" : f.State,
                    SourceLanguage = f.SourceLanguage,
                    Text = f.State == "ready" ? f.Text : null,
                    Reason = f.State == "empty" ? "empty" : f.Reason
                });
            }

            if (dto.Items.Any(i => i.State == "pending"))
            {
                dto.Status = "pending";
                dto.RetryAfterSeconds = 2;
            }
            else if (dto.Items.Count > 0 && dto.Items.All(i => i.State == "unavailable" && i.Reason == "disabled"))
            {
                dto.Status = "unavailable";
            }
            else
            {
                dto.Status = "ready";
            }
            return dto;
        }
    }

    /// <summary>
    /// S1, log-only. Judges the text a visitor is about to see (the translation when there is one, the original otherwise) against the
    /// language they read, counts the decision, and stores it on the translation row. It never changes the answer, never calls the
    /// provider, and any trouble here is swallowed: the guardian can fail, a listing page cannot.
    /// </summary>
    private async Task ObserveQualityAsync(
        ListingRef listing, ListingTranslationField field, ListingTranslationFieldDto result, string sourceText,
        StoredListingTranslation? row, Work? work, string target)
    {
        var options = _quality?.CurrentValue;
        if (options is not { Enabled: true } || _inspector is null) return;

        try
        {
            if (result.State is "empty" or "pending") return;
            var ready = result.State == "ready" && !string.IsNullOrWhiteSpace(result.Text);

            // Which row (if any) holds the text shown: the one this request just created, or the stored one when no work was needed.
            Guid? rowId = null;
            if (ready) rowId = work is null ? row?.Id : work.Claim?.RowId;

            // A stored row already inspected under the current versions: nothing to judge, nothing to count again.
            if (ready && work is null && row is not null
                && row.QualityVersion == options.QualityVersion && row.GlossaryVersion == options.GlossaryVersion) return;

            var shown = ready ? "translation" : "original";
            var evaluation = _inspector.Evaluate(ready ? result.Text! : sourceText, target, options.QualityVersion, options.GlossaryVersion);
            if (evaluation.Computed)
                TranslationQualityTelemetry.Record(
                    listing.Kind == ListingTranslationSubject.ShortStay ? "short-stay" : "property",
                    field.ToString().ToLowerInvariant(), target, shown, evaluation.Report, evaluation.Milliseconds);

            if (rowId is { } id)
                await _store.RecordQualityAsync(
                    id, (int)evaluation.Report.Quality, options.QualityVersion, options.GlossaryVersion,
                    evaluation.Report.ToDetailsJson(options.QualityVersion, shown), _time.GetUtcNow().UtcDateTime, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Translation quality inspection failed ({ExceptionType}); the answer is unaffected.", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Titles of result lists may use only <see cref="ListingTranslationOptions.ListTitleMonthlyCharacterLimit"/>
    /// characters per month, so browsing cannot use up the budget that opening a listing (description, street) needs.
    /// A soft limit on top of the hard monthly one: a few concurrent requests may overshoot it by one batch each.
    /// Titles that do not fit are left in their original language until next month or until the listing is opened.
    /// </summary>
    private async Task<List<Work>> ApplyTitleBudgetAsync(
        List<Work> work, string target, ListingTranslationOptions options, DateTime now, CancellationToken ct)
    {
        if (options.ListTitleMonthlyCharacterLimit <= 0) return work;

        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var used = await _store.GetTitleCharactersUsedSinceAsync(monthStart, ct);
        var remaining = options.ListTitleMonthlyCharacterLimit - used;

        var accepted = new List<Work>();
        long total = 0;
        foreach (var w in work)
        {
            if (total + w.Text.Length <= remaining)
            {
                accepted.Add(w);
                total += w.Text.Length;
            }
            else
            {
                Unavailable(w.Result, "quota", target, "title_quota");
            }
        }
        return accepted;
    }

    /// <summary>
    /// Decides what a field needs: nothing (empty/same language/stored/cooling down/owned elsewhere) or a provider
    /// call (returned as work). Shared by the detail page and the title lists so both obey the same rules and reuse the same rows.
    /// </summary>
    private Work? ResolveField(
        ListingRef listing, ListingTranslationField field, string text, StoredListingTranslation? row,
        string target, ListingTranslationOptions options, DateTime now, ListingTranslationFieldDto result)
    {
        if (string.IsNullOrWhiteSpace(text)) { result.State = "empty"; return null; }

        var detected = ListingLanguageDetector.Detect(text);
        if (detected is null) { Unavailable(result, "unknown_source_language", target, "unknown_language"); return null; }
        if (detected == target)
        {
            result.State = "same_language";
            result.SourceLanguage = target;
            ListingTranslationTelemetry.Outcome("same_language", target);
            return null;
        }
        if (text.Length > options.MaxFieldCharacters) { Unavailable(result, "too_long", target); return null; }

        var hash = ListingTextFingerprint.Compute(text);
        if (row is not null && row.SourceHash == hash && row.PolicyVersion == options.PolicyVersion)
        {
            switch (row.Status)
            {
                case ListingTranslationStatus.Completed when !string.IsNullOrWhiteSpace(row.TranslatedText):
                    result.State = "ready";
                    result.Text = row.TranslatedText;
                    result.SourceLanguage = row.SourceLanguage;
                    ListingTranslationTelemetry.Outcome("reused", target);
                    return null;
                case ListingTranslationStatus.SameLanguage:
                    result.State = "same_language";
                    result.SourceLanguage = row.SourceLanguage;
                    ListingTranslationTelemetry.Outcome("same_language", target);
                    return null;
                case ListingTranslationStatus.Pending when row.ClaimedUntil > now:
                    result.State = "pending";
                    ListingTranslationTelemetry.Outcome("pending_elsewhere", target);
                    return null;
                case ListingTranslationStatus.Failed when row.RetryAfter > now:
                    Unavailable(result, row.LastError == "quota" ? "quota" : "cooldown", target, "cooldown");
                    return null;
            }
        }

        return new Work
        {
            Listing = listing,
            Field = field,
            Text = text,
            Hash = hash,
            SourceHint = detected == ListingLanguageDetector.Latin ? null : detected,
            Result = result
        };
    }

    /// <summary>
    /// Claims, translates and stores the given work. The claim is per listing (so two requests for one listing can never
    /// both own it); the provider call is per source language across all claimed listings, so a list of titles costs one call.
    /// </summary>
    private async Task TranslateAsync(
        string target, List<Work> work, ListingTranslationOptions options, CancellationToken ct)
    {
        var lease = TimeSpan.FromSeconds(options.ClaimLeaseSeconds);

        // Each group shares a source-language hint, so one provider call serves it (title and description are normally one group).
        foreach (var group in work.GroupBy(w => w.SourceHint))
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var claimed = new List<Work>();

            // One transaction claims every listing of the group, so a concurrent request for the same page gets none of it.
            var perListing = group.GroupBy(w => w.Listing).Select(g => (Listing: g.Key, Members: g.ToList())).ToList();
            var claimSets = await _store.TryClaimAsync(
                perListing.Select(p => new ListingClaimRequest(
                    p.Listing,
                    p.Members.Select(w => new TranslationClaimRequest(w.Field, w.SourceHint, w.Hash, w.Text.Length)).ToList())).ToList(),
                target, options.PolicyVersion, _provider.Name, lease, now, ct);

            for (var l = 0; l < perListing.Count; l++)
            {
                var (listing, members) = perListing[l];
                var won = 0;
                for (var i = 0; i < members.Count; i++)
                {
                    members[i].Claim = claimSets[l][i];
                    if (claimSets[l][i] is not null) { claimed.Add(members[i]); won++; }
                }

                // Not claimed: another request owns it, it just finished, it is cooling down, or the listing changed/vanished.
                if (won < members.Count)
                {
                    var latest = await _store.GetAsync(listing, target, ct);
                    foreach (var w in members.Where(g => g.Claim is null))
                        ApplyLatest(w, latest.FirstOrDefault(r => r.Field == w.Field), target, options);
                }
            }

            if (claimed.Count == 0) continue;

            var characters = claimed.Sum(w => (long)w.Text.Length);
            var month = _time.GetUtcNow().UtcDateTime.ToString("yyyy-MM");
            var reserved = await _store.TryReserveBudgetAsync(month, characters, options.MonthlyCharacterLimit, now, ct);
            if (!reserved)
            {
                var retry = now.AddMinutes(options.QuotaCooldownMinutes);
                foreach (var w in claimed)
                {
                    await _store.FailAsync(w.Claim!, "quota", countAttempt: false, retry, now, CancellationToken.None);
                    Unavailable(w.Result, "quota", target);
                }
                continue;
            }

            ListingTranslationTelemetry.Characters(_provider.Name, characters);
            var (batch, outcome) = await CallProviderAsync(claimed, group.Key, target, options);

            foreach (var (w, index) in claimed.Select((w, i) => (w, i)))
            {
                var finishedAt = _time.GetUtcNow().UtcDateTime;
                if (batch.Items is not null && TryValidate(w, batch.Items[index], target, out var text, out var sourceLanguage, out var sameLanguage))
                {
                    var stored = await _store.CompleteAsync(
                        w.Listing, w.Claim!, w.Field,
                        sameLanguage ? ListingTranslationStatus.SameLanguage : ListingTranslationStatus.Completed,
                        sameLanguage ? null : text, sourceLanguage, finishedAt, CancellationToken.None);

                    if (!stored)
                    {
                        // Edited or deleted while translating (or the claim was taken over): nothing was stored.
                        w.Result.State = "pending";
                        ListingTranslationTelemetry.Outcome("source_changed", target);
                        _logger.LogInformation(
                            "Listing translation discarded: source changed or listing removed while translating. Listing {ListingId} ({Kind}), field {Field}, target {Target}.",
                            w.Listing.Id, w.Listing.Kind, w.Field, target);
                    }
                    else if (sameLanguage)
                    {
                        w.Result.State = "same_language";
                        w.Result.SourceLanguage = sourceLanguage;
                        ListingTranslationTelemetry.Outcome("same_language", target);
                    }
                    else
                    {
                        w.Result.State = "ready";
                        w.Result.Text = text;
                        w.Result.SourceLanguage = sourceLanguage;
                        ListingTranslationTelemetry.Outcome("created", target);
                    }
                    continue;
                }

                var kind = batch.Failure ?? TranslationFailureKind.Permanent;
                var attempts = w.Claim!.AttemptsBefore + 1;
                var cooldown = kind is TranslationFailureKind.Transient or TranslationFailureKind.Timeout && attempts < options.MaxAttempts
                    ? TimeSpan.FromSeconds(options.ShortCooldownSeconds * attempts)
                    : kind == TranslationFailureKind.QuotaExceeded
                        ? TimeSpan.FromMinutes(options.QuotaCooldownMinutes)
                        : TimeSpan.FromMinutes(options.LongCooldownMinutes);
                var code = kind switch
                {
                    TranslationFailureKind.Timeout => "timeout",
                    TranslationFailureKind.QuotaExceeded => "quota",
                    _ => batch.Items is not null ? "invalid_output" : "provider_error"
                };

                await _store.FailAsync(w.Claim!, code, countAttempt: true, finishedAt.Add(cooldown), finishedAt, CancellationToken.None);
                Unavailable(w.Result, code == "quota" ? "quota" : "provider_error", target, code == "timeout" ? "timeout" : code == "quota" ? "quota" : "failed");
            }

            _logger.LogInformation(
                "Listing translation batch finished. Listings {Listings}, target {Target}, fields {Fields}, characters {Characters}, outcome {Outcome}.",
                claimed.Select(w => w.Listing).Distinct().Count(), target, claimed.Count, characters, outcome);
        }
    }

    private async Task<(TranslationBatchResult Result, string Outcome)> CallProviderAsync(
        List<Work> claimed, string? sourceHint, string target, ListingTranslationOptions options)
    {
        var started = Stopwatch.GetTimestamp();
        // The request's own token is deliberately not used: if the visitor navigates away the translation still
        // finishes and is stored for the next person. The provider timeout is what bounds the work.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(options.ProviderTimeoutSeconds));
        TranslationBatchResult result;
        try
        {
            result = await _provider.TranslateAsync(claimed.Select(w => w.Text).ToList(), sourceHint, target, cts.Token);
            if (result.Items is not null && result.Items.Count != claimed.Count)
                result = TranslationBatchResult.Fail(TranslationFailureKind.Permanent);
        }
        catch (OperationCanceledException)
        {
            result = TranslationBatchResult.Fail(TranslationFailureKind.Timeout);
        }
        catch (Exception ex)
        {
            // Type only: exception messages from HTTP stacks can embed URLs; never the texts or keys.
            _logger.LogWarning("Translation provider call threw {ExceptionType}.", ex.GetType().Name);
            result = TranslationBatchResult.Fail(TranslationFailureKind.Transient);
        }

        var outcome = result.Failure is null ? "ok" : result.Failure.Value.ToString().ToLowerInvariant();
        ListingTranslationTelemetry.Duration(_provider.Name, outcome, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (result.Failure == TranslationFailureKind.Timeout) ListingTranslationTelemetry.Outcome("timeout", target);
        else if (result.Failure is not null) ListingTranslationTelemetry.Outcome("failed", target);
        return (result, outcome);
    }

    /// <summary>Never trust provider output: it must be non-blank, not absurdly longer than the source, and free of control characters.</summary>
    private static bool TryValidate(
        Work w, TranslatedText item, string target, out string? text, out string? sourceLanguage, out bool sameLanguage)
    {
        text = null;
        sameLanguage = false;
        sourceLanguage = SupportedPreferences.NormalizeLanguage(item.DetectedSourceLanguage) ?? item.DetectedSourceLanguage?.ToLowerInvariant() ?? w.SourceHint;

        if (sourceLanguage == target)
        {
            sameLanguage = true;
            return true;
        }

        var candidate = item.Text?.Trim();
        if (string.IsNullOrEmpty(candidate)) return false;
        if (candidate.Length > w.Text.Length * 4 + 100) return false;
        if (candidate.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t')) return false;

        text = candidate;
        return true;
    }

    private void ApplyLatest(Work w, StoredListingTranslation? row, string target, ListingTranslationOptions options)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        if (row is not null && row.SourceHash == w.Hash && row.PolicyVersion == options.PolicyVersion)
        {
            if (row.Status == ListingTranslationStatus.Completed && !string.IsNullOrWhiteSpace(row.TranslatedText))
            {
                w.Result.State = "ready";
                w.Result.Text = row.TranslatedText;
                w.Result.SourceLanguage = row.SourceLanguage;
                ListingTranslationTelemetry.Outcome("reused", target);
                return;
            }
            if (row.Status == ListingTranslationStatus.SameLanguage)
            {
                w.Result.State = "same_language";
                w.Result.SourceLanguage = row.SourceLanguage;
                return;
            }
            if (row.Status == ListingTranslationStatus.Failed && row.RetryAfter > now)
            {
                Unavailable(w.Result, row.LastError == "quota" ? "quota" : "cooldown", target, "cooldown");
                return;
            }
        }

        // Another request owns it right now (or the text just changed): ask again shortly.
        w.Result.State = "pending";
        ListingTranslationTelemetry.Outcome("pending_elsewhere", target);
    }

    private static void Unavailable(ListingTranslationFieldDto result, string reason, string target, string? outcome = null)
    {
        result.State = "unavailable";
        result.Reason = reason;
        ListingTranslationTelemetry.Outcome(outcome ?? reason, target);
    }

    private static void Summarise(ListingTranslationDto dto)
    {
        var fields = new[] { dto.Title, dto.Description, dto.Street }.Where(f => f.State != "empty").ToList();

        if (fields.Count == 0 || fields.All(f => f.State == "same_language"))
        {
            dto.Status = "same_language";
            return;
        }

        if (fields.Any(f => f.State == "pending"))
        {
            dto.Status = "pending";
            dto.RetryAfterSeconds = 2;
            return;
        }

        if (fields.Any(f => f.State == "ready"))
        {
            dto.Status = "ready";
            return;
        }

        dto.Status = "unavailable";
        dto.Reason = fields.Select(f => f.Reason).FirstOrDefault(r => r is not null);
    }
}
