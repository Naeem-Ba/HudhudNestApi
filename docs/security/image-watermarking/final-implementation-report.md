# Image watermarking: final implementation report

Date: 2026-12-17. Status: **implemented and tested on an isolated test cloud; NOT merged, NOT deployed, NOT used on the shared Staging/Production cloud.**
Order of the owner: implement and test, no deployment, no merge, no production or shared-Staging Cloudinary use. All of that was respected.

## 1. Verdict

The design (A′: authenticated originals, versioned named transformations, URLs signed only by the API) works end to end on a separate Cloudinary cloud and a scratch database. No unsigned, tampered or original URL opened in any test. Two things decide whether it protects anything in production, and neither is code: the legacy public photos must be migrated and retired (backfill, staged, approval-gated), and the owner must approve the logo on real photographs. Until then the system is ready but unproven in the real environment.

## 2. Scope

Done: property photos and short-stay photos. Not touched, by order: avatars, office logos and photos, admin cards, investment documents, service-request documents, social images and SVG logos, video and video thumbnails.

## 3. Branches, commits, pull requests

| Repo | Branch | Base | Pushed |
|---|---|---|---|
| `Naeem-Ba/HudhudNestApi` | `claude/project-thread-jpcgo9` | `2d3c6e0e` (master) | yes |
| `Naeem-Ba/HudhudNest` | `claude/project-thread-jpcgo9` | `50eb695` (main) | yes |

Commits and pull-request links are in the thread message that delivers this report. Nothing is merged.

## 4. Baseline

`implementation-baseline.md`: repository, branch, HEAD, clean tree, .NET 10.0.116, Angular `^20.3.34`, CloudinaryDotNet 1.29.3.

## 5. Architecture

`architecture.md`. Originals `authenticated` (never `private`: proven public in the spike), watermark applied on the derivative by named transformations `wm_vN_w{480,800,1280,1920}`, signing only in the API, JPEG and WebP through `f_auto` (no AVIF in v1), original never modified or replaced, new version without re-upload. Strict Transformations is defense in depth only.

## 6. Data model

No column, no migration: readiness equals "upload plus synchronous 480 px derivative succeeded", failure never exposes the original, the provider id is derivable from the stored reference. The stored reference is the unsigned authenticated URL.

## 7. Delivery service

`IImageDeliveryService` has exactly `Widths`, `IsManaged`, `GetUrl`, `GetSrcSet`, `GetPublishingUrl`; no member produces an original URL (architecture test). Fixed widths. Cloudinary's own signing; C# signatures match the provider's Node SDK output (reference vectors in the tests). Failure gives `null`, never the original, and logs one constant line. Signed URLs do not expire (documented; tokens untested).

## 8. Upload path

Feature flag `ImageDelivery:Enabled` (default off). On: `authenticated`, `force_strip`, synchronous eager `wm_{version}_w480` so a missing transformation fails the upload. Header validation (JPEG/PNG/WebP): at most 40 MP, side 12,000, at least 100. The signed original URL that the provider returns is stripped before storing. EXIF orientation applied, GPS removed (tested). The compactor no longer overwrites or recompresses originals.

## 9. Backfill

`backfill.md`. Dry run by default, copy not move, verify then update, resumable, idempotent, rate limited, retried, mandatory cloud and database confirmation, retire off by default. Order followed: 50 photos on the test cloud (done), Staging 50 only after separate approval (not done), plan then stop (below).

## 10. API surfaces

Explicitly mapped: property lists, details, management, my properties, upload responses, short-stay search, details, my listings, update, upload, AI listing reader, social publishing (signed watermarked JPEG), and the output guard for every other JSON surface (favorites, visits, messages, investments, home cards, map, geo search, search requests, service requests). Emails and notifications carry no photo URLs. The sitemap carries no images. `PropertyImageRepository` photo lists are covered by the guard.

## 11. Angular and edge

The client uses the API's URLs and srcsets exactly as received (`UrlService`), never builds or signs a Cloudinary URL for an authenticated photo, shows the placeholder for an unsigned authenticated reference, lists one photo once when it arrives in two sizes (`photoKey`), validates every srcset's shape, lazy loading and placeholders as before, no 1920 px on cards. The edge link-preview code prefers the page-size version of the main photo and never rewrites a signed URL. Crawlers (no Accept or `*/*`, Facebook user agent) receive JPEG; browsers receive WebP (measured).

## 12. Deletion and cleanup

File first, row kept if the provider fails (WM-DEL-01); a missing file counts as deleted; soft-deleted listings keep their rows; `DeleteImageAsync` handles `authenticated` and `upload` and invalidates the CDN.

## 13. Test results: local suites (no network)

| Suite | Result |
|---|---|
| API Application | 2957 passed |
| API Architecture | 228 passed |
| API Infrastructure (includes the opt-in real tests below, run with the test cloud configured) | 902 passed |
| API Auth | 541 passed |
| API Observability / Concurrency | 50 / 4 passed |
| API Integration (PostgreSQL, Redis, whole HTTP stack) | **1919 of 1919 passed**, 44 min 59 s. (The first run was killed by memory pressure at 1679 with only 5 failures, all short-stay upload tests whose fake image bytes did not pass the new header check; the fixture was fixed and the whole suite re-run alone.) |
| App unit (Karma, headless Chromium, no sandbox) | 2967 passed |
| App typecheck, typecheck:strict, check:i18n, audit:frontend, build:prod | all passed (audit prints pre-existing Turkish encoding warnings) |
| Edge functions | 157 passed |

The integration run was made before two compile-only edits (a numeric cast and nullability attributes that removed four warnings); Application, Architecture, Auth and Infrastructure suites were re-run after them and the solution builds without errors. Warnings of the solution: pre-existing ones only.

Named local tests added: 39 delivery-service test cases including signature vectors (`SEC_LOG_01` logs hold no signature or secret; `PERF_01` signing budget), header reader tests, mapping tests, `Only_a_bare_authenticated_url_of_this_cloud_is_managed`, `WM-DEL-01`, architecture guards (no original member, no `Overwrite = true` in media code, handlers use the listing upload), app specs for `UrlService`, API mapping, gallery, and edge previews.

## 14. Test results: real Cloudinary (isolated test cloud, Free plan)

Environment: separate cloud (not the production cloud: the test refuses to run if the cloud name equals `CLOUDINARY_PROD_CLOUD_NAME`), `SPIKE_CONFIRM_NOT_PROD=yes`, fresh public id per test (the CDN caches earlier answers), synthetic fixtures only, each test removes its own assets (verified: 0 left). Evidence: `real-provider-tests.trx` (project folder). Last run: 75 passed, 0 failed (these tests plus the delivery-service unit tests), 1 min 41 s.

| ID | What | Result | Time |
|---|---|---|---|
| BF-01 | dry run changes nothing in the database or the cloud | 1/1 passed | 3.5 s |
| BF-02 | apply: every photo is copied, verified and switched; signed derivatives open, originals do not; rerun is a no-op | 1/1 passed | 41.3 s |
| BF-03 | a limited run stops at the limit and a second run resumes with the rest | 1/1 passed | 18.5 s |
| BF-04 | a missing public original and an out-of-limits image fail without touching their rows | 1/1 passed | 4.5 s |
| BF-05 | retire: the public copy goes only after the row points at the verified authenticated copy | 1/1 passed | 5.8 s |
| BF-06 | transformed or foreign URLs are skipped with a reason, not guessed | 1/1 passed | 1.1 s |
| BF-07 | a stale authenticated asset with different bytes fails verification and is not deleted | 1/1 passed | 10.0 s |
| BF-08 | the public-id prefix keeps a run inside its own folder | 1/1 passed | 1.1 s |
| BF-09 | the report carries the old and new reference of each migrated photo and no signature, key or secret | 1/1 passed | 5.4 s |
| RC-01 | upload stores an authenticated original, with no signature in the stored reference | 1/1 passed | 1.3 s |
| RC-02 | the stored reference (original, unsigned) is refused with 401 | 1/1 passed | 2.3 s |
| RC-03 | the signed delivery URL opens, and the eager 480 derivative is ready at once | 1/1 passed | 1.9 s |
| RC-04 | tampered signature, unsigned delivery path, edited size and dropped watermark are refused | 1/1 passed | 2.8 s |
| RC-05 | every approved width is delivered, JPEG and WebP, and never wider than requested | 4/4 passed | 12.0 s |
| RC-06 | EXIF orientation 1..8 comes out upright (4:5 and 5:4 swap as expected) | 8/8 passed | 17.5 s |
| RC-07 | the delivered derivative carries no GPS or camera metadata | 1/1 passed | 2.2 s |
| RC-08 | a new watermark version (wm_v2) serves the same photo without re-upload, v1 URLs keep working | 1/1 passed | 2.6 s |
| RC-09 | PNG and WebP uploads are accepted and delivered | 2/2 passed | 4.9 s |
| RC-10 | a corrupt file is rejected and leaves no asset behind | 1/1 passed | 1.4 s |
| RC-11 | a missing named transformation fails the upload; no unprotected original is stored | 1/1 passed | 1.0 s |
| RC-12 | delete removes the asset from the provider (verified through the Admin API) | 1/1 passed | 2.4 s |
| RC-13 | deleting an asset that does not exist is not an error (idempotent) | 1/1 passed | 0.5 s |
| RC-14 | srcset from the API contains only signed, watermarked URLs | 1/1 passed | 4.5 s |
| RC-15 | the social publishing URL is a signed watermarked JPEG that a crawler without Accept negotiation can fetch | 1/1 passed | 2.2 s |

Failure history: RC-04 once failed in a run (`badSig answered 200`). Cause: the test's tampering regex did not match when the real signature contained a dash (8 base64url characters can), so nothing was tampered. Not a defect of the service. Fixed in the test and in `smoke.mjs` check 5, and the tests now assert that every tampered URL differs from the original. 8 consecutive reruns passed.

## 15. Backfill results

See `backfill.md`: BF-01..BF-09 (table above), plus the CLI run on 50 photos: 50 migrated, 0 failed, 122.9 s, second run 0 candidates, independent Node-SDK check 50 of 50 (stored references authenticated and unsigned, signed derivatives 200, stored references 401). The test cloud folder was cleaned afterwards. Not run on Staging; not run on Production.

## 16. Operational smoke test

`operations-and-rollback.md`: 9 of 9 checks passed on the test cloud. It cannot read the Strict setting (observes it) and says nothing about later dashboard changes.

## 17. Cost and performance

`cost-and-performance.md`. Measured: signing 70 µs per URL (about 3 ms per 40-card page), 977 transformations used 0.98 credit, backfill about 2.4 s per photo. Estimates: 1,000 photos about 6 to 8 credits, 10,000 photos about 60 to 80 credits (does not fit one Free month), re-version costs the same again, storage doubled until retire.

## 18. Visual design

The v1 watermark is the official logo in white with a dark edge and soft shadow, bottom-right, 16 % of the image width, 3 % margin, 85 % opacity, no tiling. The contact sheet (`contact-sheet/`) showed the first version was weak on bright areas; the edge and shadow were strengthened and the new parameters are in `make_watermark_logo.py` (the test cloud's `wm_v1` still holds the earlier lighter logo; `wm_v3` there is the adopted design; a real cloud gets the new `watermark-logo-v1.png` through `provision.mjs`). **The design is NOT approved**: it was judged on synthetic images only and needs the owner's decision on real photographs.

## 19. Security review

`security-review.md`: no Critical or High finding in the code; three Medium findings found and fixed (guard matched embedded or foreign URLs, backfill pattern accepted transformed URLs, delete order). Two High rollout risks remain by nature: legacy public photos stay public until backfilled and retired, and an older API build breaks authenticated photos.

## 20. Open items, decisions, next steps

Not tested: Cloudinary signed tokens (expiry), `rename` with `to_type`, AVIF, the real Production/Staging cloud, the real library size and plan limits, the logo on real photographs, CI (GitHub Actions is billing-blocked: nothing ran in CI, and the changed-code coverage gate cannot be confirmed; the backfill runner is covered by opt-in real tests that CI skips).

Decisions needed from the owner:

1. Approve the code for review and merge (two pull requests, draft).
2. Approve the logo on real photographs (send 5 to 10 real listing photos or approve using them from the test cloud).
3. Decide the cloud: Staging and Production share one Cloudinary cloud, so provisioning the named transformations is harmless but enabling Strict, the feature flag and any backfill there affect both. Either create a separate Staging cloud, or approve running the 50-photo Staging stage on the shared one.
4. Provide the real image count and the Cloudinary usage page so the cost estimate can become a number.
5. Plan for the rest after the 50-photo Staging stage: batches of 500 at 30 per minute (about 17 minutes each), a database export before each batch, a pause between batches, `--retire-legacy` only after a stable period. No production run until separately approved.

Remember to rotate the spike API secret (it appeared in an early spike transcript).
