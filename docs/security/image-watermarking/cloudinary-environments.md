# Cloudinary environments, separation and secret rotation

Status of 2026-12-17. Cloud names, keys and secrets are deliberately not written here.

## 1. Which cloud serves what

| Environment | Cloud | Evidence |
|---|---|---|
| Production | The production cloud (`Cloudinary__CloudName` of the VPS API). Folder root `hudhudnest/`, no prefix. | `docs/operations/environments-and-release-flow.md` (storage row) |
| Staging | **The same cloud as Production.** Isolation is only a folder root: Staging uploads go under `staging/` automatically. | same row: "نفس الـ cloud (الخطة المجانية = بيئة واحدة)"; `STAGING-TEST-REPORT.md`: "stored under the `staging/` Cloudinary folder" |
| Test (this work) | A **separate** cloud created by the owner for the spike: Free plan, 25 credits, `CLOUDINARY_SPIKE_*` variables, `SPIKE_CONFIRM_NOT_PROD=yes`. Its name differs from the production cloud (the real tests refuse to run otherwise). | spike report, `RealBackfillTests`/`RealCloudinaryWatermarkTests` guards |

So: **yes, Staging and Production really share one cloud**, one API key pair and one plan quota. Known leak between them (environments doc, finding 6): Staging images uploaded before the `staging/` root existed may sit in production folders.

## 2. What a change in the shared cloud affects (both environments)

| Thing | Cloud-wide? | Consequence |
|---|---|---|
| **Strict transformations** (dashboard) | Yes | With it ON, every client-built `f_auto,q_auto,w_N,c_limit` URL of a *public* asset answers **401** in the old and the new app (measured on the test cloud, compatibility cell M1b): unmigrated listing photos, avatars, logos, home cards break in both environments. **Must stay OFF** (the design does not need it). |
| Named transformations `wm_vN_wW` and the logo layer asset | Yes (one namespace per cloud) | Creating them is additive and harmless; a wrong definition would affect every environment that uses that version. Versioned: never edit, add a new version. |
| Backfill `--retire-legacy` | Yes, by public id | Deletes the public asset whatever environment's database pointed at it. Hence the mandatory `--public-id-prefix` (`staging/` or `hudhudnest/`). |
| Delete flow (`DeleteImageAsync`) | By public id | Staging code can only delete what a Staging row references; legacy Staging rows pointing at production folders are the risk (finding 6). |
| API key and secret | Yes | One leaked secret exposes both environments. |
| Plan quota (credits, Admin API 500 calls/hour, storage) | Yes | A Staging backfill spends Production's quota. Estimates: `cost-and-performance.md`. |
| Feature flag `ImageDelivery:Enabled` | No (per API deployment) | But once ON in an environment, photos uploaded there are authenticated and an older API build of that environment cannot show them. |

Dashboard settings that need a manual, separately approved change (none was changed by this work): Strict transformations (leave OFF); nothing else is required. Provisioning the named transformations is done by `ops/watermark/provision.mjs`, not by hand.

## 3. Recommendation: a separate cloud for Staging

Create a second Cloudinary cloud (product environment) for Staging with its own API key and secret, and point the Staging API at it (`Cloudinary__CloudName`, `__ApiKey`, `__ApiSecret`, keep `Cloudinary__FolderPrefix` or drop it). Why: Staging could then run the feature flag, a Strict experiment and the 50-photo backfill without any effect on Production, a Staging secret leak would not expose Production, and quota is no longer shared. Cost: no money if the plan allows another environment (the owner already created the test cloud, so at least one more exists on his account; the plan limit was **not** verified). Limits: older Staging photos stay in the production cloud (their public URLs keep working; a delete from Staging for them would find nothing in the new cloud), and the new cloud must be provisioned (`provision.mjs`, smoke test) before use. The existing test cloud could be reused for this only after it is emptied and its Strict setting is set back to OFF; that is the owner's call. This document changes nothing in any dashboard.

## 4. Secret rotation: the spike cloud secret

State, checked 2026-12-17: the spike API secret appeared once in a transcript (first run, raw SDK error). The credentials configured in the working session **still authenticate** (`api.ping` ok), so they have **not been rotated as far as can be observed**; whether they are the same value that leaked cannot be told from here. The value was searched for (names only, never printed) in both repositories, the working directories and the project watermark folder: it is in no file. No GitHub workflow references the spike variables (CI uses placeholders `ci` / `recovery-drill`). Nothing was rotated by this work; rotation needs the owner's dashboard access.

Where to update when the secret is rotated (new key pair; revoke the old one after the update):

1. Cloudinary dashboard of the test cloud: API Keys, generate a new pair, revoke the old one. (Owner.)
2. The variables `CLOUDINARY_SPIKE_API_KEY` and `CLOUDINARY_SPIKE_API_SECRET` of the Claude cloud environment that runs these sessions (environment secrets, not the repositories).
3. Any local shell or script where they were exported for `ops/watermark` or the real tests (`RealCloudinaryWatermarkTests`, `RealBackfillTests`, `review-real-photos.mjs`); they read only environment variables.
4. Nothing else: no repository file, workflow, `appsettings` or Render/VPS setting uses the spike credentials. The previous transcript cannot be edited, so rotation is the only remedy.

Rotation of the **production** secret is a different, larger operation (VPS `api.env`, any CI secret, backup jobs) and is not part of this work; if it were ever exposed, follow `docs/operations/required-recovery-secrets.md`.

## Leaving this cloud: another Cloudinary cloud, or the VPS

Question from the owner (2026-12-17): if the Cloudinary cloud is changed, or the photos are kept on the VPS, does the feature keep working?

What the code does today (verified in `CloudinaryImageDeliveryService`): a stored photo reference is "managed" only if it starts with `https://res.cloudinary.com/<this cloud name>/image/authenticated/`. Anything else is returned unchanged, with no signature and no watermark.

| Change | What happens to photos already stored | What is needed |
|---|---|---|
| Same Cloudinary cloud, flag off | Unchanged legacy behaviour (public originals, no watermark). | Nothing. |
| **A different Cloudinary cloud** (new account or a new cloud for Production) | Rows still point at the old cloud name, so they are not managed there. The page would show the old unsigned authenticated URL, which answers 401 (broken image). | Provision the new cloud (logo layer, `wm_v1_*` named transformations), copy every original into it as `authenticated` under the same public id, rewrite the stored URLs, keep the old cloud until all rows are verified. The backfill tool copies inside one cloud only; a cross-cloud copy is an extension that does not exist yet. |
| **Photos on the VPS** | A URL that is not Cloudinary passes through untouched: the photo shows, but with no watermark and no protection. The watermark, the signing and the srcset are Cloudinary features and do not exist on the VPS. | A new `IMediaStorageService` and `IImageDeliveryService` implementation: private originals on disk, an image engine that stamps the logo (for example ImageSharp in the API, or imgproxy beside Caddy), HMAC-signed URLs, a derivative cache, backups and a migration that exports the originals from Cloudinary first. The controllers, DTOs and the Angular app would not change, because the app uses URLs as received. This is a real piece of work, not a setting. |

The photos are in Cloudinary today, not on the VPS: "keeping them on the VPS" would first need an export of the originals.
