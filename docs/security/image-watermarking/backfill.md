# Backfill of legacy public photos

Moves photos stored before this work (public `upload` assets) to authenticated storage. Tool: `tools/HudhudNestApi.ImageBackfill`; logic: `HudhudNestApi.Infrastructure/Media/Backfill/ListingImageBackfill.cs`.

## Per photo (a COPY, never a move)

1. Select rows of `PropertyImages` and `ShortStayListingPhotos` whose `Url` is a plain public original (`.../image/upload/v<digits>/...`, our cloud). A URL with a transformation segment, another cloud, or no provider id is **skipped with a reason**, never guessed (test BF-06).
2. Download the public original. Refuse if it fails the image limits (header read).
3. Upload a byte-identical copy as `authenticated` under the same provider id (`overwrite=false`), with the synchronous eager `wm_{version}_w480`.
4. Verify: stored `bytes` equals the downloaded length; width/height equal the header; type is `authenticated`; the signed 480 derivative answers 200; the unsigned stored reference answers **401**.
5. Only then `UPDATE` the row to the unsigned authenticated reference, guarded by `WHERE Id = @id AND Url = @oldUrl` (a row that changed meanwhile is left alone).
6. `--retire-legacy` (off by default): delete the public copy, only for rows already switched and verified.

If verification fails, the copy is removed **only if this run created it**; a pre-existing authenticated asset with different bytes is never overwritten or deleted (BF-07). The public original is never touched before step 6.

## Safety

* Dry run is the default. `--apply` is required to change anything.
* `--confirm-cloud <name>` and `--confirm-database <name>` are mandatory and must equal what the process is configured with, so the wrong environment cannot be hit by habit.
* Credentials come only from environment variables, never from arguments or files; no signed URL, key or secret is written to the report or console.
* Production and the shared Staging cloud are not to be used until separately approved (this work ran on an isolated test cloud and a scratch PostgreSQL database).

## Controls

| Option | Meaning |
|---|---|
| `--max-images N` | stop after N photos (staged runs: 50, then the rest) |
| `--batch-size N` | rows read per page (keyset by Id) |
| `--max-per-minute N` | rate limit (default 30) |
| `--max-attempts N` | retries for transient failures (429, 5xx, timeouts) with 1 s / 4 s / 16 s backoff |
| `--public-id-prefix P` | only photos whose provider id starts with P |
| `--report PATH` | JSON lines, one per photo, plus a summary line |

**Resume and idempotency:** a row already pointing at an authenticated copy is not a candidate, so a re-run continues with the rest and a second full run does nothing (BF-02, CLI run: `candidates 0`). Failed rows stay as they were and are reported; they are retried by the next run, not within the same one.

## Run order agreed with the owner

1. 50 photos on the isolated test cloud, with review (**done**, evidence below).
2. 50 photos on Staging: only after a separate approval, and only after the Staging cloud decision (it is the same cloud as Production).
3. Plan for the rest, then stop for approval. No production run.

## Evidence (test cloud, scratch database)

* `BF-01` dry run changes nothing. `BF-02` 12 photos (8 property, 4 short-stay) all migrated; signed derivative 200, stored reference 401, public copy still there; rerun = 0 candidates. `BF-03` limited run + resume. `BF-04` missing public original and out-of-limit image fail with rows untouched and nothing half-created. `BF-05` retire. `BF-06` skip rules. `BF-07` stale asset protected. `BF-08` prefix isolation.
* CLI, 50 photos (40 property images, 10 short-stay photos): `candidates 50, migrated 50, failed 0`, 122.9 s at the 120/min cap, second run `candidates 0`. Independent re-check with Cloudinary's Node SDK signing: 50/50 stored references authenticated and unsigned in the database, 50/50 signed derivatives 200, 50/50 stored references 401. Files: `backfill-50-report.jsonl`, `backfill-50-independent-verification.json` (project folder `watermark-audit/implementation/evidence/`).
* A real bug was found by BF-06 and fixed before the 50-photo run: the first URL pattern accepted transformed URLs and would have downloaded a cropped derivative as if it were the original.

## Not covered (be aware)

* `ThumbnailUrl` columns are not touched (never populated in practice; any value is still rewritten by the JSON guard).
* Soft-deleted photos whose provider asset still exists are not migrated or cleaned.
* `rename` with `to_type` was not used (copy is safer: the public original stays until retired); its behaviour on existing assets remains untested.
* Cached CDN copies of a retired public URL can keep answering for a while even with invalidation; test BF-05 checks the provider state (Admin API), not the CDN edge.
