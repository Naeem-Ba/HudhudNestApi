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
