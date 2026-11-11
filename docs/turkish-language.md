# Turkish (tr) in the API

Turkish is the fourth supported language (ar, en, de, tr). The app side is documented in the app repo
(`docs/TURKISH-LANGUAGE.md`). This file covers the API: scope, architecture, files, database changes,
tests, limitations, deployment and rollback.

## Two separate systems

1. **Interface language** (app files, notifications, e-mail and SMS templates the API writes itself): fixed, human-written Turkish.
2. **Listing auto-translation** (title, description, street of a listing, `docs/listing-translation.md`): machine translation, stored per
   (listing, field, target language), invalidated by the SHA-256 of the source text.

They share only the language code list (`SupportedPreferences.Languages`). Each has its own tests.

## What changed

| Area | Change |
|---|---|
| Language list | `SupportedPreferences`: `Turkish = "tr"`, `Languages = ar, en, de, tr`. Every validator/normaliser that reads it (user preference, registration, security-alert language, recipient language, listing translation endpoint) accepts `tr` / `tr-TR`. |
| Listing translation | `ListingLanguageDetector` detects Turkish; `DeepLTranslationProvider` maps `tr` to `TR` (source and target); the check constraint `CK_ListingTranslations_TargetLanguage` allows `'tr'`. Endpoints accept `lang=tr`. |
| Notifications | `NotificationCatalog.Turkish.cs`: all 143 in-app notification templates in Turkish (same placeholders as English, enforced by a test). A missing Turkish key falls back to English, then Arabic, never a raw key. |
| E-mail | Turkish for the confirmation mail, password reset, the four security alerts (failed login, password-change request, account locked, password changed) and admin-action notices. |
| SMS / WhatsApp | OTP SMS text in Turkish. The WhatsApp template language is configuration (`WhatsAppCloud:TemplateLanguages`); a `tr` entry needs a template approved in Meta (until then Turkish readers get the configured default). |
| Search | `SearchTextNormalizer` folds ı İ → i, ş → s, ç → c, ğ → g (C# and SQL halves of the same rule). `Properties.SearchText` is a stored generated column, so a migration recreates it. `LocationTextNormalizer` folds `ı` (the other Turkish letters already decompose) and `GuessLanguage` returns `tr`. |
| App update | `CheckAppUpdate` accepts `language=tr`; release notes fall back to English (no Turkish column). |

## Files

Changed: `SupportedPreferences.cs`, `NotificationCatalog.cs`, `ListingLanguageDetector.cs`, `DeepLTranslationProvider.cs`,
`ListingTranslationConfiguration.cs`, `SearchTextNormalizer.cs`, `LocationTextNormalizer.cs`, `SecurityAlertTemplates.cs`,
`EmailConfirmationTemplate.cs`, `PasswordResetEmailTemplate.cs`, `AdminActionEmailNotifier.cs`, `OtpMessageLanguage.cs`,
`CheckAppUpdateQueryValidator.cs`, doc comments in the translation/auth interfaces, `ListingTranslationsController.cs` (error text),
`ci/migration-risk-baseline.json`, `docs/listing-translation.md`, `docs/phone-password-authentication-and-reverification.md`.
New: `NotificationCatalog.Turkish.cs`, migration `20261111084603_AddTurkishSupport` (+ Designer, snapshot), tests listed below.

## Database changes (one migration, `AddTurkishSupport`, classified HIGH_RISK)

1. `CK_ListingTranslations_TargetLanguage` is dropped and re-created with `('ar','de','en','tr')`. No row changes.
2. `Properties.SearchText` (stored generated column) and its trigram GIN index `IX_Properties_SearchText_Trigram` are dropped and re-created with
   the Turkish fold in the `translate()` call. A stored generated column's expression cannot be altered in place, so this **rewrites the
   Properties table once under a lock**. The table is small today; deploy in a quiet moment. `SearchText` is derived, no data is lost.
   (EF's auto-generated `AlterColumn` does nothing on PostgreSQL for this change, which is why the migration is written explicitly; Up and
   Down were verified by applying, rolling back and re-applying against a real database.)
3. Down restores the old expression and constraint. It first deletes the cached `tr` rows of `ListingTranslations` (machine translations,
   rebuilt on demand; the original listing text is never stored there).

No other schema change. If the owner prefers no table rewrite, the search part can be split out and dropped; Turkish would then still be
case-insensitive for the exact letters typed but not ASCII-tolerant (`Igdir` would not find `Iğdır`).

## Search behaviour (verified on PostgreSQL 16, collation `C.UTF-8`)

| Typed | Finds |
|---|---|
| `İstanbul`, `istanbul`, `ISTANBUL`, `İSTANBUL`, `Istanbul` | `İstanbul` and `Istanbul` |
| `Iğdır`, `IĞDIR`, `ığdır`, `igdir`, `IGDIR` | `Iğdır` |
| `Şişli`, `ŞİŞLİ`, `sisli` | `Şişli` |
| `Çankaya`, `ÇANKAYA`, `cankaya` | `Çankaya` |
| `Güneş`, `GÜNEŞ`, `gunes`-style (`günes`) | `Güneş` |
| `Çağrı`, `ÇAĞRI`, `cagri` | `Çağrı` |
| `Üsküdar`, `üsküdar`, `ÜSKÜDAR` | `Üsküdar` |

`ö` and `ü` are **deliberately not folded** (German also uses them and a fold would merge Schön/Schon; the existing German behaviour and
test are unchanged). Consequence: `Uskudar` typed without the umlauts does **not** find `Üsküdar`. This is an open product decision.
The C# normaliser and the PostgreSQL generated column are asserted equal by an integration test on the same Turkish sample.
The production database collation is not known to this work; case-insensitivity of `ILIKE` for `Ü/İ/Ç/Ş/Ğ` depends on a UTF-8 collation
(the folds for `İ ş ç ğ ı` do not: they are explicit `translate()` mappings).

## Tests (all executed locally on real PostgreSQL 16 + Redis, CI-equivalent environment)

| Suite | Result |
|---|---|
| Application.Tests | 2198 passed (includes detector, search folding, location folding, preferences, app-update language) |
| Infrastructure.Tests | 706 passed (catalog parity for tr, DeepL `TR` mapping) |
| Auth.Tests | 534 passed (Turkish e-mail, security alerts, admin notices, OTP SMS) |
| Architecture / Concurrency / Observability | green (Architecture's source-encoding guard caught a U+FFFD literal in a new test; fixed) |
| Integration.Tests | see final report |
| Listing translation on PostgreSQL | 49 passed, including 10 new Turkish scenarios: ar→tr, tr→ar/en/de, en/de→tr, upper-case `KİRALIK`, ASCII-typed Turkish, edit invalidates only the edited field, 25 concurrent opens = 1 provider call, provider failure / exception / no provider never blocks the listing and stores no success, short-stay, HTTP contract, DB constraint |
| `dotnet format --verify-no-changes`, migration risk gate | pass |

GitHub Actions was not used (private-repo quota); these local runs replace it and the PR's own CI will run when quota allows.

## Known limitations

- No real provider call was made (no DeepL key; none may be added without the owner's approval). DeepL's `TR` support is by its public language list, not by a live test.
- Place names, release notes: no Turkish columns; English is shown.
- Turkish in notification e-mail/SMS was written without a native review.
- The detector is heuristic: a Turkish title consisting only of a name with ö/ü (e.g. `Üsküdar`) is `latin` and the provider detects the source once.
- WhatsApp OTP in Turkish needs a Meta-approved template.
- Social auto-posts (Telegram/Facebook/Instagram) are Arabic/English only, as before (German has none either); not part of this work.
- Not tested against the production database collation, nor on Staging.

## Deployment (manual)

1. Take the usual pre-deploy backup. 2. Run the Migrator (`AddTurkishSupport`) in a quiet moment. 3. Deploy the API.
4. Only then release the app, so users who choose Turkish are accepted by the API.
5. Staging smoke: `POST /api/properties/{id}/translation?lang=tr` (with `Enabled=false` or no provider it answers `unavailable`, never an error), search for `Istanbul` and `İstanbul`.

## Rollback

Application rollback is safe: the old code never writes `tr`, ignores the folded text, and the extra constraint value is harmless.
Database rollback: `dotnet ef database update 20261109112557_AddLocationCatalog` (Down as described above); the user preference `tr` of
accounts that chose it would then be invalid for the old validator, so roll the database back only together with the application.
