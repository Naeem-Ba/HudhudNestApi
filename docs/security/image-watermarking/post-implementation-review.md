# Image watermarking: post-implementation review and release readiness gate

Date: 2026-12-17. Reviewed: API pull request #524 (branch `claude/project-thread-jpcgo9`) and app pull request #405. The review read the code and the tests, not only the implementation report. Nothing was merged, deployed or run against Production or the shared Staging cloud; every provider test used the separate test cloud with synthetic images.

## 1. Verdict

**Not ready for Staging on the shared cloud, not ready for Production.** The code is sound for what it claims, but five things stand between it and a release: the changed-code coverage gate (fixed; it passes in CI on `23c0d551`, section 8), the logo has not been approved on real photographs, the Staging cloud decision, a rollout rule found in this review (Strict transformations must stay OFF), and an operational constraint (an older API build cannot open authenticated photos). The app pull request was merged to `main` by the owner at 18:29 UTC, before this review; it is not deployed and is compatible with the old and the new API (section 4).

## 2. Independent review: the twelve points

| # | Point | Result | Evidence |
|---|---|---|---|
| 1 | Cloudinary signature correctness | PASS | Signing is the SDK's own (`Signed(true)` over the whole path, named transformation plus `f_auto,q_auto` inside the signed chain); unit vectors against an independent Node-SDK signing; real cloud: valid 200, tampered signature, edited size, dropped watermark and unsigned path all refused (RC-03/04, matrix M8a). |
| 2 | No path returns the original | PASS | `IImageDeliveryService` has no original member (architecture test); every JSON string passes `ManagedImageUrlJsonConverter`; the only places that touch a provider `SecureUrl` are the upload (stripped) and the video confirm (out of scope); `CreatePrivateDownloadUrl` serves investment and service-request documents (private type, expiring, out of scope). |
| 3 | No signed original URLs | PASS, hardened | `StripSignature` on every authenticated upload and in the backfill; **new guard (R-06)**: if a signature survives stripping, the asset is removed and the upload fails (MS-06). Database and report assertions in FB-02/BF-09. |
| 4 | No free transformations in Angular | PASS with a caveat | For managed URLs the app uses what the API sent; an unsigned authenticated reference becomes the placeholder; a srcset with one client-made candidate is rejected (M5c, M7). The app still builds `f_auto,q_auto,w_N,c_limit` for **public legacy** `/upload/` URLs, as before; under Strict that is refused (R-01). |
| 5 | No signature or secret in logs | PASS | The media code has two log statements, neither with a URL or key; the .NET SDK surfaces only the provider message; the Node ops scripts print only the message (the SDK's raw error object embeds the key and secret, which is how the spike secret leaked once). Reports carry references without signatures (BF-09, FB-02). |
| 6 | All API surfaces | PASS | Property and short-stay mapping plus the global output guard cover favorites, visits, messages, investments, home cards, map and search cards. Not JSON: social publishing uses `GetPublishingUrl`; no hub or notification payload carries a listing photo (searched). |
| 7 | Upload and delete paths | PASS | Upload with the flag on and off, provider refusal, provider down, odd signature, delete of both types and idempotent delete: RC-01..13 on the real cloud and MS-01..08 in CI; delete order (provider first, row only on success): WM-DEL-01. |
| 8 | API and frontend together | PASS | Section 4, 13 cells executed on the test cloud. |
| 9 | Undocumented breaking changes | PASS, with two notes | New fields are additive (`*SrcSet`). URL **values** change once the flag is on or a row is backfilled; public URLs keep working until retire. After retire, a public URL stored outside these two tables (an email, a note) stops working; the only in-database copy is `SocialPostContents.ImageUrl` (R-03, guarded). |
| 10 | Unnecessary migration | PASS | No file under `Migrations/` changed; no column added. |
| 11 | Scope | PASS | Changed production code touches property and short-stay photos, their social publishing, the AI listing reader (reads property photos) and the delivery infrastructure; none of avatars, logos, home cards, investment or service documents, video. |
| 12 | Test files or credentials in the repositories | PASS | No `.env`, key or evidence file tracked; the spike secret value is in no file of either repository, the working copies or the project folder (searched by value, names only); the `Secret Scan` CI job passed; test fixtures are synthetic. |

## 3. Findings

| ID | Severity | Finding | Status |
|---|---|---|---|
| R-01 | **High (rollout)** | With Strict transformations ON, client-built `f_auto,q_auto,w_N,c_limit` URLs of public assets answer 401 in the old **and** the new app (M1b). Enabling it on the shared cloud would break unmigrated listing photos, avatars, logos, home cards in both environments. The design does not need it (originals are `authenticated`). The earlier docs called it "defense in depth, enable it". | Docs corrected; the smoke test now only observes Strict (`--expect-strict`); both runbooks forbid it. The owner should confirm the production setting is OFF. |
| R-02 | Medium | Changed-code coverage gate failed in CI on the first push: lines 55.77 % (needs 70), branches 46.54 % (needs 60). The backfill runner and the photo storage were covered only by opt-in real-cloud tests that CI skips. | Fixed: CI-runnable tests with a local provider stand-in (FB-01..13, MS-01..08), header-reader edge cases. Locally, even without the integration suite: lines 78.5 %, branches 62.5 %. CI result in section 8 (passed on `23c0d551`). |
| R-03 | Medium | `--retire-legacy` would delete a public copy that a social post (`SocialPostContents.ImageUrl`) or another photo row still points at (reposts and regeneration would break). | Fixed: retire keeps referenced copies and reports why (BF-10, FB-10/11). |
| R-04 | Medium | No tested way back after a backfill (a hand-written SQL in the runbook). | Fixed: `--restore-from <report>`; dry run by default, deletes nothing, refuses retired or changed rows (BF-11, FB-12). Found while testing: a retired file keeps answering 200 from the CDN, so existence is asked of the Admin API (restricted to `type=upload`; without it the authenticated copy of the same id counted as public). |
| R-05 | Low | `--retire-legacy` without a folder root could delete the other environment's public originals on the shared cloud. | Fixed: it now requires `--public-id-prefix`. |
| R-06 | Low | Defense in depth for a still-signed stored original. | Fixed (MS-06). |
| R-07 | Operational constraint | An older API build returns the stored unsigned reference of an authenticated photo: HTTP 401 in the browser (M6a). So rolling the API binary back after the flag was on is unsafe for every photo uploaded since; after a backfill it is safe only for restored rows. | Documented as a constraint in the runbooks (rollback table); the backfill must not start before the rollback rehearsal on Staging passes. Proven by provider behaviour and the unchanged old mapper code; **the old binary itself was not run**. |
| R-08 | Low | Listing cards have no image error fallback (`appImageFallback` exists on the gallery, home cards, my listings, not on the list cards). A failed delivery shows a broken image. Pre-existing for every image. | Open, not changed (out of scope). |
| R-09 | Info | `Production Gate` run #1136 on master (the standards merge) failed in "Mandatory Staging Deploy + E2E Smoke": Staging runs commit `8d1b726…`, not the master commit. Not this pull request; it is Staging/deploy state on master. | Reported; not touched. |

## 4. Compatibility matrix (executed, test cloud, synthetic images)

Method: the real old (`50eb695`) and new (`main`) `UrlService` were bundled and executed in Node, fed with real signed, unsigned and legacy URLs of assets in the test cloud; every URL used a never-requested width so a cached answer cannot hide a refusal. Result file: `compat-matrix-result.json` in the project folder. The old API and the old app *binaries* were not started; the old API's behaviour is established by its unchanged code (the old mapper returns the stored `Url`) and by what the provider answers for that value.

| Cell | Scenario | Expected | Result |
|---|---|---|---|
| M1a | old API + legacy public photo, untransformed original | 200 | PASS |
| M1b | old API + legacy photo, old app builds `f_auto,q_auto,w_N,c_limit` | 200 if Strict off | **401 with Strict ON** (R-01) |
| M2 | new API (flag off or not backfilled) + legacy photo, new app | same URL as the old app | PASS (identical; 401 under Strict like M1b) |
| M3 | new API + authenticated photo, signed URL | 200 | PASS |
| M4a/b | **old app** + new API: the old client leaves a signed URL unchanged and it opens | unchanged, 200 | PASS |
| M5a/b/c | new app + new API: URL used as received; API srcset accepted; a srcset with a client-made candidate rejected | as stated | PASS |
| M6a | **old API** + authenticated photo: the stored reference it would return | broken | **401 (broken image)** = R-07 |
| M7 | new app + old API + authenticated reference | placeholder, no broken request | PASS |
| M8a/b | tampered signature; unknown watermark version (missing provisioning) | 401; 4xx | PASS (401; 400) |

Rollback to an earlier release: see R-07 and the runbook table. Safe release order: provision (additive) → API with the flag OFF → app → watch → flag ON (no older API build may serve) → backfill in stages → stability period → retire last.

## 5. Backfill review (code and tests)

| Property | Result | Evidence |
|---|---|---|
| Dry run (default) | PASS | FB-01, BF-01: no database or provider call |
| Idempotency, resume | PASS | FB-02/03, BF-02/03, CLI 50-photo run: second run 0 candidates |
| Rate limit | PASS (by code and run) | minimum gap per photo from `--max-per-minute`; 50 photos in 122.9 s at the 120/min cap; no test asserts the gap itself |
| Retry | PASS | FB-04: transient is retried with 1 s / 4 s / 16 s, refusal is not, give-up leaves the row |
| Cloud and database confirmation | PASS (by code) | CLI refuses unless both names are typed; no automated test of the CLI argument handling (it is a thin shell) |
| Original never deleted before the new copy verifies; old copy never deleted without approval | PASS | copy not move; verification before the database update; retire off by default, prefix required, referenced copies kept (FB-05/10/11, BF-05/10) |
| Nothing outside scope; unknown URLs not guessed | PASS | FB-08, BF-06, BF-08 prefix |
| Reports (old and new reference, no signature or secret) | PASS | FB-02, BF-09 |
| Undo | PASS (new) | FB-12, BF-11 |
| Verification failure removes only a copy this run created | PASS | FB-05/06, BF-07 |

Separate runbooks: `runbook-staging.md`, `runbook-production.md`. No backfill was run on any shared cloud.

## 6. CI

GitHub Actions is available again (it ran on both pull requests). App #405 on `b036ae7`: `Audit + Build Angular Production` and `Home protection tests (Playwright)` passed (iOS and Android jobs are skipped by their own policy); merged by the owner. API #524 on `387a1ddd`: everything passed except `Validate staged coverage thresholds` (R-02), in both workflows. After master moved (warnings-as-errors, engineering standards), master was merged into the branch (no conflicts, no history rewrite) and the solution builds with 0 warnings. Fix commit `23c0d551`: CI result for it is recorded in section 8.

Local runs on the merged tree: Application 2965, Architecture 228, Infrastructure 914 (26 opt-in real tests skipped without cloud credentials), Auth 541, Observability 50; the integration suite ran in full (1919 of 1919) on the previous code and is run by CI. `dotnet format --verify-no-changes` clean.

## 7. Real-photo logo test

Not run: **BLOCKED, no real photographs yet.** The kit is ready: `ops/watermark/real-photo-review/` (`review-real-photos.mjs`, `compose-review-sheet.py`, `README.md`). It refuses to run unless the cloud is the declared test cloud, the photos and the output are outside any git repository, and there are 5 to 12 files; it uploads them as authenticated assets, downloads the signed derivatives of the old logo (`wm_v1` on the test cloud) and the adopted one (`wm_v3`, the design in `make_watermark_logo.py`), deletes every asset it created even after a failure, and builds side-by-side sheets with the bottom-right corner at 3x. Self-tested with six synthetic images (bright and dark corners): 6 uploaded, 12 derivatives, 6 sheets, 0 assets left. It changes no design and approves nothing.

## 8. Release gate

| Item | Status | Why |
|---|---|---|
| Review: API PR #524 | **PASS** | 12 points reviewed; 6 findings fixed in the branch; R-07 and R-08 open (documented) |
| Review: app PR #405 | **PASS** (merged by the owner before this review) | reviewed afterwards: no defect found; not deployed |
| CI: app | **PASS** | `b036ae7` |
| CI: API | **PASS on `23c0d551`** (FAIL earlier on `387a1ddd`) | coverage gate failed, fixed by CI-runnable tests; all required checks green; deploy jobs skipped by policy |
| Security | **PASS** for the code | no Critical or High open in code; R-01 is a rollout rule |
| Compatibility | **PASS with a constraint** | 13 cells; R-07 |
| Visual approval | **BLOCKED** | needs 5 to 12 real photographs and the owner's decision |
| Staging readiness | **BLOCKED** | cloud decision, logo approval, approval to run |
| Backfill readiness | **BLOCKED** | Staging stages and the rollback rehearsal not done; no approval |
| Production readiness | **BLOCKED** | everything above, plus a green CI on the deployed commit and Strict confirmed OFF |
| Master Production Gate (#1136) | **FAIL, not this work** | Staging deploy state (R-09) |

CI on `23c0d551` (completed 2026-12-17 20:18 UTC): every required check passed, including `Build + Test + PostGIS Migrations` and `Build, Test and Container Gate` with `Validate staged coverage thresholds`, the performance gate, observability gate, Redis drill, secret scan, supply chain and repo hygiene. Skipped by design on a pull request: production deployment, staging deploy and smoke, database recovery gate, Redis staging failover. The docs commit that follows this one changes no code.

## 9. What is needed from the owner

1. Upload 5 to 12 real property photos (not screenshots) so the logo can be compared; the sheets are for his eyes only.
2. Decide the Staging cloud: separate cloud (recommended) or the shared one inside `staging/`.
3. Confirm Strict transformations is OFF on the production cloud (dashboard; nothing was changed).
4. Rotate the spike API secret (`cloudinary-environments.md`, section 4); it has not been rotated.
5. Send the real photo count and a Cloudinary usage screenshot for the cost estimate.
