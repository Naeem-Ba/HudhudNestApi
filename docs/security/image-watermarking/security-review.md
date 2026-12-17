# Image watermarking: independent security review

Reviewer: a second pass over the finished diff, written as an attacker and as an operator, after the tests below were green. Scope: both repositories on branch `claude/project-thread-jpcgo9`, the ops scripts, the backfill tool. Severity scale: Critical (originals reachable by anyone), High (a realistic path to originals or secrets), Medium, Low, Info.

## Result

No Critical and no High finding **in the code under review**. Two High risks remain that are not defects but facts about the rollout, and they are listed first because they decide whether the protection exists in production at all.

## Residual risks of the rollout (decisions, not bugs)

| # | Severity | Risk | Handling |
|---|---|---|---|
| R1 | High until the backfill and `--retire-legacy` run | Every photo uploaded before this work is a **public** `upload` asset with a public original URL. The watermark protects nothing for them until they are migrated and their public copy is removed. Even then, URLs already copied elsewhere and CDN edge copies can outlive the retirement. | Backfill tool (tested on the test cloud, 50 of 50), staged and approval-gated. Not run on Staging or Production. |
| R2 | High if ordering is ignored | An older API build, started after photos became authenticated, returns the unopenable stored reference: images break (a denial of display, not a leak). | Deploy order in `operations-and-rollback.md`; never backfill while an older API can serve. |

## Findings

| ID | Severity | Finding | Status |
|---|---|---|---|
| F1 | Medium | The output guard (`ManagedImageUrlJsonConverter`) would treat any string that *contained* an authenticated URL as a photo reference (and replace the whole string, e.g. a chat message that quoted a URL) and would sign garbage from a URL of another cloud. | **Fixed.** `IsManaged` now needs a bare `https://res.cloudinary.com/<this cloud>/image/authenticated/...` with no whitespace. Test `Only_a_bare_authenticated_url_of_this_cloud_is_managed` (5 cases). |
| F2 | Medium | The backfill pattern accepted transformed URLs and would have downloaded a cropped derivative as the "original". Found by BF-06 before any 50-photo run. | **Fixed** (`image/upload/v<digits>/` only). |
| F3 | Medium | Deleting a photo dropped the database row first, so a provider failure left an unreferenced original (possibly private and unwatermarked) that nobody could find. | **Fixed.** File first, row kept on failure (WM-DEL-01). Soft-deleted listings keep their rows, so remaining orphans are traceable. |
| F4 | Low | `GET`-style surfaces that echo a client-supplied string containing a stored reference could be used as a signing oracle for **watermarked 800 px derivatives** of photos whose provider id the caller already knows. Provider ids contain a GUID and are not exposed anywhere; the result is the picture the site already publishes. Originals can never be signed. | Accepted. Reduced further by F1. |
| F5 | Low | Signed URLs have no expiry (tokens untested). A leaked derivative URL cannot be revoked except by deleting the asset. | Accepted by design, documented. Revisit with Cloudinary tokens if the owner wants expiry. |
| F6 | Low | The logo is a single centred, rotated overlay (no tiling). A crop that removes it also removes the middle of the photo. | Accepted by design; the earlier bottom-right design was croppable and was replaced on 2026-12-17. |
| F7 | Low | Moderators and admins see the watermarked derivative, never the original (the guard covers admin DTOs). Reviewing an original is not possible through the API. | Accepted; a dedicated signed original view would be a new, audited feature, deliberately not built. |
| F8 | Low | Angular bound the API's `srcset` for the short-stay card without a shape check. A srcset is not an execution sink, but an altered API could point it at another host. | **Fixed.** All srcsets go through `UrlService.acceptApiSrcSet` (every candidate must be a signed delivery URL). |
| F9 | Info | The backfill's HTTP client follows redirects. The URL pattern pins host and cloud, so only Cloudinary is ever contacted. | Accepted. |
| F10 | Info | Strict Transformations can only be observed, not read, through the API. | Smoke check 8 observes it; documented. |
| F11 | Info | The upload response `secure_url` of an authenticated asset is a **signed original URL**. | Handled: `StripSignature` before storing, tested; an architecture test also forbids `Overwrite = true` in media code. |

## What was checked and held

* No member of `IImageDeliveryService` can return or sign an original (architecture test lists the exact members).
* The signing key only exists in the API process; the browser, the edge functions and the Node/ops tools never sign a photo URL. The only place that holds the secret apart from the API are the ops scripts, which read it from environment variables and print only `error.message` (the SDK's raw error object embeds `api_key:api_secret`; one early run of the spike leaked a spike secret that way, which is why the owner was told to rotate it).
* Logs: the delivery service logs one constant line; the test `SEC_LOG_01` proves failure paths log no signature, secret, key, URL or provider id. The API never fetches an image to serve a read, so no HTTP client logs a signed URL.
* Tamper tests against the real provider (RC-04): bad signature, signature removed, size changed, watermark dropped, original requested: all 401.
* A missing named transformation or corrupt file never leaves a stored asset (RC-10, RC-11).
* Metadata: EXIF orientation 1 to 8 applied, GPS and camera data absent from derivatives (RC-06, RC-07).
* Database writes by the backfill happen only after verification, are optimistic (`WHERE Url = old`), and the tool refuses to run without both confirmations.
* Dry run is the default; credentials never appear on a command line, in a report or in the repository.

## Not tested (honest list)

Cloudinary signed tokens/expiry; `rename` with `to_type`; AVIF; behaviour on the real Production/Staging cloud (not touched); the Cloudinary plan's real limits for the real image count; the logo on real photographs (only synthetic images were used: needs the owner's visual approval).
