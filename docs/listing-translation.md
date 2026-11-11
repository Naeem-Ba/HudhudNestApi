# Automatic listing translation

Translates a listing's **title**, **description** and (sale/rent) **street** (not other structured data, not user messages) between
Arabic, German, English and Turkish, stores the result permanently in PostgreSQL and reuses it for every user.
Covers sale/rent listings and short-stay listings.

## Endpoints

| Listing kind | Endpoint |
|---|---|
| Sale / rent | `POST /api/properties/{id}/translation?lang=ar\|de\|en\|tr` |
| Short-stay | `POST /api/short-stay/listings/{id}/translation?lang=ar\|de\|en\|tr` |

Anonymous, rate limit `listing-translation` (30/min per client), `Cache-Control: no-store`. POST on
purpose: a first call can spend provider quota and must not be triggered by prefetchers. The listing
detail endpoints are unchanged and never wait for a translation.

Answer: `status` is `ready`, `pending` (another request is translating; ask again after
`retryAfterSeconds`), `same_language` or `unavailable`; each field (`title`, `description`) has its own
state. 404 when the listing is missing, deleted, unpublished, expired or taken down.

## Titles of lists (home page, search, short-stay list)

`POST /api/listing-translations/titles?lang=ar|de|en|tr` with body
`{"items":[{"kind":"property"|"short-stay","id":"<guid>"}, ...]}` (1 to `MaxTitlesPerRequest`, default 30; more, an
unknown kind, an empty id or an unsupported language is 400). Anonymous, rate limit `listing-title-translation`
(60/min per client), `Cache-Control: no-store`. The app calls it once per page of results, right after the list has
loaded, and keeps showing the original titles until the answer arrives.

- **Same rows as the detail page.** A title translated for a list is the `Field = 1` row of the listing, so opening the
  listing later sends only the description (and street) to the provider, and a title translated on the detail page is
  already there for the next list. Source-hash invalidation, policy version, claims and cooldowns are exactly the same code
  (`ResolveField`/`TranslateAsync`).
- **One provider call per page and source language**, not one per listing. The claim covers the whole page in one
  transaction (advisory locks in a fixed order), so two visitors loading the same page at once cause one call; the
  other gets `pending` items and asks again after `retryAfterSeconds`. Titles already in the visitor's language
  (`same_language`) and stored titles are free.
- **Answer per item**: `state` is `ready` (with `text`), `pending`, `same_language` or `unavailable` (`reason`:
  `not_found` for a missing/unpublished/deleted/taken-down listing, which is never translated, `quota`, `disabled`,
  `cooldown`, `provider_error`, ...). One stale card never fails the page. `status` is `ready`, `pending` or `unavailable`.
- **Cost limits.** Titles are about 50 characters, but every browsed listing is a candidate. Besides the hard
  `MonthlyCharacterLimit`, list titles may use only `ListTitleMonthlyCharacterLimit` (default 150,000, 0 = no separate
  limit) characters per UTC month, measured from the title rows completed this month, so browsing cannot use up the
  budget that opening a listing needs. It is a soft limit (a few simultaneous requests can overshoot it by one page); titles
  that do not fit stay in the original language (`quota`) and are translated when the listing is opened.
  Abuse ceiling: each listing/language pair is translated at most once, so calling the endpoint in a loop costs the
  catalogue once, not per request.
- Switches: `TitleBatchEnabled` (off: lists are not translated and no stored title is served either; opening a listing still
  works), `CreationEnabled` (stored titles still served, nothing new created), `Enabled` (everything).

## Street, city and district

- **Street** is a third translated field (`Field = 3`, column `Properties.Street`), same hash/claim rules. It is
  never read, sent to the provider or returned when the owner hid the exact location
  (`HideExactLocation`), exactly like the detail endpoint blanks it. Short-stay listings have no street.
- **City and district are not machine-translated.** The listing stores them as text in the owner's language;
  the app re-resolves the stored governorate/district ids (or, for older listings, the stored text) against
  the fixed Arabic/English names of the `Governorates`/`Districts` tables (`LocationNamesService`). German
  uses the English name (no German column); Turkish also uses the English name (no Turkish column, place
  names are not translated). Unknown places are shown as stored.

## Storage and validity

Table `ListingTranslations`, one row per (listing, field, target language), unique per listing kind
(partial unique indexes; exactly one of `PropertyId`/`ShortStayListingId` is set, enforced by a check
constraint). Rows cascade-delete with a permanently deleted listing; a soft-deleted listing keeps its rows
but they are unreachable (EF filter, endpoint 404).

A stored row is valid only if its `SourceHash` equals the SHA-256 (hex, UTF-8) of the listing's **current**
text and its `PolicyVersion` equals the configured one. This is checked on every read, so an edit
invalidates exactly the edited field, with no hook in the edit path. Re-translation happens at the first
later request.

## Concurrency

A request claims the missing/stale fields in one transaction under `pg_advisory_xact_lock` and an
`INSERT ... ON CONFLICT ... DO UPDATE ... WHERE <stale | abandoned lease | cooldown passed>`; fields of
one request go to the provider in one batched call per source language. The result is committed only if
the claim token still matches and the listing is not deleted and its text hash is unchanged. Works across
instances; a crashed instance's claim expires after `ClaimLeaseSeconds`.

## Failure, cost and switches

- Provider call: timeout `ProviderTimeoutSeconds` (6), independent of the client request.
- Failures: retry after 30 s x attempts, then `LongCooldownMinutes` (6 h) after `MaxAttempts` (3); permanent
  provider errors use the long cooldown at once. Quota exhaustion: `QuotaCooldownMinutes` (10).
- Monthly budget: `MonthlyCharacterLimit` (400,000; DeepL API Free allows 500,000) reserved atomically
  before each provider call (`TranslationMonthlyUsages`). Stored translations are still served at zero.
- Switches: `Enabled` (everything off), `CreationEnabled` (serve stored, create nothing), `PolicyVersion`
  (bump to invalidate everything). A store/database error answers `unavailable`, never a 500.
- Text above `MaxFieldCharacters` (6000) or of unclassifiable language is left alone.

## Turkish (tr)

Turkish is a fourth target **and** source language of this system. It is independent of the UI language
files (`tr.json` in the app): the UI is translated by people/files, listing text is translated by the provider.

- `SupportedPreferences.Languages` = ar, en, de, tr; the endpoint accepts `tr` / `tr-TR`.
- `ListingLanguageDetector` recognises Turkish (letters ğ ı ş İ, ç weakly, a Turkish word list, upper-case
  `KİRALIK`/`KIRALIK`, text typed without Turkish letters). ö/ü alone stay ambiguous with German and are
  classified `latin`, which lets the provider detect the source once (the answer is stored).
- DeepL: source and target `TR`.
- Database: `CK_ListingTranslations_TargetLanguage` allows `'tr'` (migration `AddTurkishSupport`).
- Same rules as every other language: source hash invalidation, one provider call under concurrency, original
  text always available, provider failure never blocks the listing, quota/kill-switches apply.
- Tests: `ListingTranslationPostgresTests` (Turkish_* scenarios on real PostgreSQL), `ListingLanguageDetectorTests`,
  `DeepLTranslationProviderTests`.

## Provider

`ITranslationProvider` (batch). Default `None`: nothing is sent anywhere. To enable DeepL set, on the server
only: `ListingTranslation__Provider=DeepL` and `ListingTranslation__DeepL__ApiKey=<key>` (a key ending in
`:fx` uses api-free.deepl.com). With DeepL selected and no key the API logs a warning at first use and
translates nothing. The app never holds a key.

## Rollout (manual)

1. Run the Migrator (`AddListingTranslations`, `ListingTranslationsShortStay`, `ListingTranslationStreetField`; all additive; `AddTurkishSupport` widens the language check and rebuilds `Properties.SearchText`, see docs/turkish-language.md).
2. Deploy the API.
3. Set the provider variables; test on Staging with a real key (not yet done by anyone).
4. Release the app (main -> release, Netlify publish; new Android build for the native app).

## Not verified

No real provider call has ever been made (no key). DeepL's Arabic and Turkish support and Free-plan terms for this use
are to be confirmed by the owner. Translation quality, and the real-device/RTL look, are not measured.
