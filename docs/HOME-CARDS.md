# Smart home carousel (`/api/home-cards`)

The home page shows one carousel instead of a static phrase. It mixes two kinds of card:

* **property cards** - on-market listings matched to the visitor's interest and area (featured listings first when they pass the same gates);
* **promo cards** - campaign cards written by the marketing team in the dashboard (`/api/admin/home-cards`).

Everything is decided on the server. The browser sends only what the visitor typed or allowed; every value is range-checked and a bad value is dropped (the page never fails because of a parameter).

## 1. Which interest is used (exactly one, never blended)

| # | Source | Where it comes from |
|---|--------|---------------------|
| 1 | Current search | the hero form of this visit (place and/or specifications) |
| 2 | Saved search | the signed-in caller's own most recent, non-paused saved search (user id from the token only) |
| 3 | Last searched area | governorate id kept on the visitor's device |
| 4 | Device location | only after the visitor allowed it; rounded to ~1 km, never stored or logged |
| 5 | Default area | the account's home governorate, else `HomeCards:DefaultGovernorateId` |

A current search with specifications but no place takes its *place* (only) from sources 3-5. Nothing known = newest listings plus campaigns.

## 2. Tiers: the order of expansion

`SameNeighborhood -> SameDistrict -> Ring1 (2 km) -> Ring2 (5 km) -> Ring3 (10 km) -> Ring4 (20 km) -> SameGovernorate -> OtherGovernorate`.

Distance is computed in PostgreSQL/PostGIS (`ORDER BY "GeoLocation" <-> point LIMIT n`, the existing GiST index), so only the nearest `CandidateLimit` rows are read whatever the table size. Featured listings are read in a second bounded query so a paid listing in the right area is considered even when 100+ ordinary ones are closer. Coordinates never leave the database layer; the engine only gets a distance.

The walk opens one tier at a time and **stops as soon as `TargetPropertyCards` suitable listings were found**. A farther tier is never opened just because it holds more, and a nearer one is never skipped.

## 3. Score

```
final = (0.55 * match + 0.30 * geo + 0.12 * featured + 0.03 * recency) / 1.00
```

* `match` (0-1): weighted average over **only the specifications the visitor gave** - listing type 30, property type 25, price 20, rooms 10, area 8, floor 4. A value the listing does not have earns `MissingValueScore` (0.5) for that spec - neutral, never an exclusion. Ranges fall linearly to 0 across a tolerance (price 30 %). Prices in another currency are converted with the stored rates; a currency with no rate is neutral.
* `geo`: `1, .95, .90, .80, .65, .50, .35, .15` for the eight tiers in order (`TierGeoScores`).
* `featured`: counts only for a listing whose paid window is open **and** that passed the gates below; never in another governorate.
* `recency`: linear over `RecencyDays` (30).

Gates (a listing that fails is never shown, whatever it paid for):

* a rental is never shown to someone who asked to buy (and vice versa); a property type the listing definitely is not is never shown (`ForRentAndSale` and a missing type are not mismatches) - also enforced in SQL;
* `match >= 0.55` (`MinSpecScore`);
* another governorate needs at least two specifications **and** `match >= 0.90`, and can be switched off (`AllowOtherGovernorates`).

At most `MaxFeaturedCards` (4) carry the featured label; surplus featured listings may appear as ordinary cards. Short-stay is a separate catalogue: for a short-stay intent only campaigns are shown.

## 4. Campaign cards

Lifecycle: **Draft -> Published <-> Paused -> Archived** (stored). `Scheduled` and `Expired` are *derived* from `StartsAtUtc` / `EndsAtUtc`, so a card appears and disappears on time without a background job. A card is visible only while `Published` and inside its window.

* Publish needs Arabic, complete text in every language that exists, and (when the button is on) a link and a button label in every language. All problems are returned together as codes (HTTP 422, e.g. `ARABIC_REQUIRED`, `LANGUAGE_INCOMPLETE:en`, `CTA_LABEL_MISSING:de`, `CTA_REQUIRES_LINK`, `SCHEDULE_END_BEFORE_START`, `SCHEDULE_ALREADY_ENDED`). Editing a live card cannot leave it half-written.
* A visitor gets a card only in a language it was written in; nothing is machine-translated.
* Targeting: account audience (everyone / signed-in / guests / offices only / agents only; office = `AgencyOwner`, agent = `Agent` or `AgencyAgent`, a guest is never either), search intent (sale / rent / short-stay - never guessed), governorates (a district or neighbourhood visitor is matched through its governorate).
* Links: an internal path (`/search?...`) or `https` to an allow-listed host (`HomeCards:AllowedExternalHosts`); never `//host`, `javascript:`, userinfo, other ports, `/api`, `/admin`, `/auth`, `/assets`, `..`, control characters.
* Priority 0-100: `>= PinnedPriority` (90) goes first; the others are interleaved after every `PromoEvery` (3) property cards.
* Only an archived card can be deleted (409 `CARD_MUST_BE_ARCHIVED`); deletion is soft and the statistics stay.

## 5. Statistics

`POST /api/home-cards/{id}/impression|click` (anonymous, rate limit `marketing-events`). Counted once per **card x kind x viewer x day** by a unique index, so a burst or a double tap never double counts. The viewer is a keyed hash (the same key the listing counters use, with its own prefix); bots, test traffic and administrators are not counted; a card that is not live answers 404 and is never counted. Breakdown by day, language, device (mobile/tablet/desktop) and governorate; CTR = clicks / impressions.

## 6. Privacy and cost

* The answer depends only on the *resolved interest* (area + specifications), the language and the viewer class (guest / signed-in, plus office and agent). The cache key (`homecards:v2:{language}:{viewerClass}:...`, 60 s) holds no identity, so one visitor's saved search cannot reach another, and the response carries `Cache-Control: no-store`.
* No coordinates, owner or contact data are in the response; the interest source is reported only as a word (`CurrentSearch`, `SavedSearch`, ...).
* A failure in matching still serves the campaigns; a failure in both gives an empty list and the page shows its own state.

## 7. Configuration (`HomeCards:*`)

`Enabled`, `RotationSeconds` (7, clamped 4-30), `CacheSeconds` (60), `TargetPropertyCards` (6), `MaxFeaturedCards` (4), `MaxPromoCards` (3), `PinnedPriority` (90), `PromoEvery` (3), `CandidateLimit` (120), `RingsKm` (2,5,10,20), `TierGeoScores`, `AllowOtherGovernorates`, `MinSpecScore`, `MinSpecScoreOtherGovernorate`, the four final-score weights, the six spec weights, `MissingValueScore`, `PriceTolerance`, `AllowedExternalHosts`, `DefaultGovernorateId`. The defaults are pinned by `HomeCardOptionsDefaultsTests`.

## 8. Known limits

* The 120 nearest listings are scored; if every one of them fails the gates the answer can be shorter than the target (the featured query mitigates this for paid listings).
* `HomeCardEvents` has no retention job yet (one row per viewer per card per kind per day).
* Listing titles are the owner's own text (the app adds its translation bar as on other lists).
* Saved searches do not carry text, place name or amenities, so those do not influence the carousel.

## Automatic translation (2026-12-07)

* In an admin save, a non-Arabic language sent with `isAuto: true` is translated by the server from the Arabic text (title, description and, when present, the button label) through the existing `ITranslationProvider` (DeepL when `ListingTranslation__Provider=DeepL` and `ListingTranslation__DeepL__ApiKey` are set). Arabic is never automatic.
* The stored row keeps `IsAutoTranslated` and a SHA-256 `SourceHash` of the Arabic text. Saving again with unchanged Arabic reuses the stored translation (no provider call); changed Arabic is translated again. Editing a language by hand (`isAuto: false`) makes it manual.
* Nothing is cut and nothing is half-saved. The save is refused with 422 and codes `TRANSLATION_UNAVAILABLE:xx` (no provider key), `TRANSLATION_FAILED:xx`, `TRANSLATION_TOO_LONG:xx` (over 80 / 240 / 30 characters), `TRANSLATION_QUOTA:xx` (the monthly character budget is spent) or `TRANSLATION_NEEDS_ARABIC`.
* Every provider call is paid from the same monthly budget as listing translation (`ListingTranslation:MonthlyCharacterLimit`, UTC month, one atomic reservation per call, made BEFORE the call). Characters reserved for a call that then fails are not returned, exactly like the listing engine. An unchanged Arabic source, a manual language and a missing provider never touch the budget.
* Migration `AddHomeCardAutoTranslation` is additive (two columns on `HomeCardTranslations`). Not covered by the listing-translation monthly character limits.
