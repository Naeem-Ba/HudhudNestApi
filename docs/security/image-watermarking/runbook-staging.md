# Runbook: Staging (watermark rollout)

Nothing here has been executed. Each stage needs its own approval from the owner; stop at every "Gate". Read `cloudinary-environments.md` first: today Staging and Production share one cloud.

## Decision before anything: which cloud?

* **A (recommended): a separate Staging cloud.** Create it, put its credentials on the Staging API, provision it, then run everything below on it. Production is never touched.
* **B: the shared cloud.** Only with the owner's explicit approval, and only inside the `staging/` folder root: every backfill command carries `--public-id-prefix staging/`, **never** `--retire-legacy`, Strict stays OFF, and the 50-photo stage spends Production's quota. Staging rows that still point at production folders (environments doc, finding 6) are skipped by the prefix.

## Stage 0: preparation (no data changes)

1. Confirm the Staging API runs the build of this branch and `ImageDelivery__Enabled=false`. The new API with the flag off changes nothing visible (cells M2/M3 of the compatibility matrix).
2. Provision the named transformations on the chosen cloud: `provision.mjs --version v1 --logo watermark-logo-v1.png --layer <folder>/watermark/logo_v1 --confirm-cloud <cloud>` (`--dry-run` first). The version name on the test cloud was `wm_v3` for the adopted design; on a new cloud it is `v1`.
3. `smoke.mjs --version v1 --expect-strict off`: 9 of 9 must pass. Keep the output.
4. **Gate 1:** the owner has seen the logo on real photographs (`ops/watermark/real-photo-review`) and approved the design. No Staging flag before this.

## Stage 1: flag on, new uploads only

5. Set `ImageDelivery__Enabled=true` on the Staging API, only if no older API build can still serve Staging traffic (it would show a 401 for every new photo; cell M6a).
6. Upload a property photo and a short-stay photo through the app: the page shows the logo in the centre, rotated and faint, the original URL is not reachable, the response carries only `t_wm_` URLs (checked with `smoke.mjs` plus the browser's network tab).
7. **Gate 2:** owner review of those pages.

## Stage 2: backfill of 50 photos

8. Export `Id`, `Url`, `PublicId` of `PropertyImages` and `ShortStayListingPhotos` of the Staging database. Record the cloud usage page (credits) before.
9. Dry run: `dotnet run --project tools/HudhudNestApi.ImageBackfill -- --confirm-cloud <cloud> --confirm-database <db> --public-id-prefix <staging root>` (variables `ConnectionStrings__DefaultConnection`, `Cloudinary__*`, `ImageDelivery__WatermarkVersion=v1`, never on the command line). Read the candidates.
10. Apply 50: add `--apply --max-images 50 --report ./staging-50.jsonl`. Expect `failed 0`. A rerun must say `candidates` for the remaining photos only.
11. Verify independently: for ten of them, the page shows the watermarked photo, the stored reference answers 401, the signed 800 URL answers 200. Record the credits used.
12. **Rollback rehearsal (mandatory before Gate 3):** `--restore-from ./staging-50.jsonl` as a dry run, then with `--apply`; the pages show the public photos again; run the apply backfill again. This proves the undo path on real Staging data.
13. **Gate 3:** the owner approves the result. The rest of Staging (batches of 500, 30 per minute, a database export before each) and any production step need separate approvals.

## Never in Staging

`--retire-legacy` on the shared cloud; enabling Strict transformations; editing or deleting a named transformation or the logo layer; deleting authenticated originals.
