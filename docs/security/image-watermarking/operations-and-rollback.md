# Image watermarking: operations, smoke tests and rollback

## Preparing a cloud (once per cloud, never on a cloud that serves production before approval)

1. Dashboard, Settings > Security: enable **Strict transformations** (cloud-wide; shared Staging/Production cloud means this affects both, so it is a decision, not a step to take casually). It is defense in depth only: the originals are protected by the `authenticated` type with or without it.
2. Create the logo layer and the named transformations: `ops/watermark/provision.mjs --version v1 --logo watermark-logo-v1.png --layer hudhudnest/watermark/logo_v1 --confirm-cloud <cloud>` (credentials in `PROVISION_*` environment variables; `--dry-run` prints the definitions first).
3. Run the smoke test (below) and keep its output.
4. Deploy the new API with `ImageDelivery__Enabled=false`. The new API delivers already-authenticated photos signed and passes legacy photos through, so this step changes nothing visible.
5. Turn the flag on (new uploads become authenticated), then run the backfill in stages.

**Order matters:** never run the backfill, or enable the flag, while an older API build can still serve traffic. An older build knows nothing about authenticated photos and would return the unopenable stored reference (HTTP 401 in the browser).

## Operational smoke test

`node ops/watermark/smoke.mjs --version v1` with `SMOKE_CLOUD_NAME/KEY/SECRET`. It uploads two tiny synthetic images (one authenticated, one public), checks, and deletes both. Exit code 0 means every check passed.

| # | Check | Last result (test cloud) |
|---|---|---|
| 1 | original is stored as `authenticated` | PASS |
| 2 | original without signature gives 401 | PASS |
| 3 | approved named transformation, signed, gives 200 | PASS |
| 4 | same without signature gives 401 | PASS |
| 5 | tampered signature gives 401 | PASS |
| 6 | signed path edited to drop or alter the watermark is not 200 | PASS |
| 7 | `f_auto,q_auto` inside the signed chain works | PASS (webp) |
| 8 | Strict is on: an unapproved transformation on a public asset gives 401 | PASS |
| 9 | derivative carries no EXIF/XMP marker | PASS |

**What it cannot prove.** Strict transformations cannot be read through the API (only `folder_mode` is returned), so check 8 *observes* it with a fresh, never-requested width (a cached answer would hide a refusal). It says nothing about a dashboard setting that is changed later; run it after any Cloudinary settings change and on a schedule if the owner wants continuous assurance. It uses its own synthetic images and cleans up after itself.

## Cache residue

The CDN caches by URL. After a photo is deleted or retired, edge copies of URLs requested earlier can keep answering for a while even with `invalidate`. Any test of "now refused" must use a URL that was never requested before. Deleting an asset is the only way to revoke a signed derivative URL, because signatures do not expire.

## Rollback

| Situation | Action |
|---|---|
| Before any backfill, flag was on | set `ImageDelivery__Enabled=false`. New uploads are public again. Photos uploaded while it was on stay authenticated and keep being delivered signed (they have no public URL); they are the only ones to worry about, and they are listed by `ImageDelivery` period. No deletion is needed. |
| After a backfill | the public copies still exist until `--retire-legacy` was run. Every `migrated` line of the backfill `--report` holds `OldUrl` (the public original) and `NewUrl` (the unsigned authenticated reference), so a row can be pointed back at its public copy with an `UPDATE ... SET "Url" = OldUrl WHERE "Id" = ... AND "Url" = NewUrl`. **Do not use `--retire-legacy` until the system has been stable for the agreed period**: after it, the public copy is gone and the only way back is to re-create it from the authenticated original. |
| Watermark looks wrong | provision a new version (`wm_v2_*`), change `ImageDelivery__WatermarkVersion`. Nothing is re-uploaded. v1 URLs already issued keep working. |
| Provider outage | uploads fail with the existing storage message; reads are unaffected (nothing is fetched while reading). |
| Never | delete old named transformations, logo layers or the authenticated originals while any URL may be stored, cached or emailed. |

Before every backfill stage: keep the `--report` file and export `Url`, `PublicId` of both photo tables, and record the cloud usage page. (The 50-photo report of 2026-12-17 was written before the report carried the URLs; it lists ids only.)
