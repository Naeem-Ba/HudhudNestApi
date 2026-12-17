# Runbook: Production (watermark rollout)

**Not approved. Nothing here has been executed.** Every numbered step needs the owner's explicit approval, one by one. The release gate in `post-implementation-review.md` must have no FAIL and no BLOCKED on a path this runbook uses.

## Preconditions (all must hold)

* CI green on the exact commit that is deployed (`Production Gate` and `CI`), changed-code coverage included.
* The logo approved by the owner on real photographs; Staging stages 0 to 2 (`runbook-staging.md`) finished, including the rollback rehearsal.
* Strict transformations **OFF** on the production cloud (verify with `smoke.mjs --expect-strict off`).
* A database export of both photo tables (`Id`, `Url`, `PublicId`) and a screenshot of the cloud usage page.
* The rollback workflows (`vps-rollback.yml`, `rollback-production.yml`) put an earlier API build back. An earlier build **cannot open authenticated photos** (cell M6a); that is the operational constraint of this release. From step 5 on, do not use it without first reading "Rollback" below.

## Order (the order is the safety)

1. **Provision (additive, cloud-wide):** `provision.mjs --version v1 ... --dry-run`, then for real after approval; `smoke.mjs --version v1 --expect-strict off` must pass 9 of 9.
2. **Deploy the API, flag OFF** (`VPS Release`, `deploy=true`). No migration is involved (no schema change in this work). Check `/api/operational/version` shows the intended commit. Effect: none visible; photos already authenticated would be signed, there are none yet.
3. **Deploy the app** (main to release pull request, merge commit, then the Netlify publish). It is compatible with the old and the new API in every cell of the matrix (M2, M4, M5, M7). The app change is already on `main` (PR #405 merged 2026-12-17), so the next release carries it.
4. Watch for a day: listing pages, image errors in the browser console and the API logs.
5. **Enable the flag** (`ImageDelivery__Enabled=true`, restart). From here, new uploads are authenticated, and an older API build can no longer show them. Check one real upload end to end.
6. **Backfill stage 1:** dry run, then `--apply --max-images 50 --public-id-prefix hudhudnest/ --report`. Verify as in the Staging runbook. Stop and approve.
7. **Backfill in batches** of 500 at 30 per minute (Admin API limit 500 per hour is not used by the apply path; transformations and storage credits are, see `cost-and-performance.md`: 10,000 photos worst case about 80 credits, more than a Free month). A database export and the cloud usage page before each batch, one report file per batch.
8. **Stability period** agreed with the owner (suggested: 14 days, no image complaints, credits as predicted).
9. **Retire (one-way):** `--retire-legacy --public-id-prefix hudhudnest/` in batches, only after approval. It keeps any public copy still referenced by a social post or another row. After it, the only way back is re-creating public copies from the authenticated originals by hand.

## Rollback

| Where you are | Safe action |
|---|---|
| Steps 1 to 4 | Roll back the API or the app freely; the provisioned transformations are inert. |
| Step 5 onward, no backfill yet | Set `ImageDelivery__Enabled=false`: new uploads become public again. **Do not roll the API binary back below this release**: photos uploaded while the flag was on are authenticated and have no public copy; an older build shows them as 401. List them before any binary rollback: rows whose `Url` contains `/image/authenticated/`. |
| After a backfill, before retire | `--restore-from <batch report> --apply` points the migrated rows back at their public copies (database only, nothing deleted; refuses rows whose public copy is gone). Then an older API is safe for those rows only. Photos uploaded after the flag went on cannot be restored this way. |
| After retire | No automatic way back. This is why retire is last and separately approved. |

## Never

Enabling Strict; editing or deleting a named transformation, the logo layer or authenticated originals while any URL may be stored, cached or emailed; running the backfill while an older API build can still serve traffic; `--retire-legacy` without the folder prefix; running any of this from a session that has not been told the step is approved.
