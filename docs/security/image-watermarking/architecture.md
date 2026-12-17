# Image watermarking: architecture (design A′)

## Rule

A listing photo reaches a client **only** as a watermarked, size-limited derivative, through a URL signed by the API. The original file is stored with Cloudinary's `authenticated` delivery type and no URL this system produces opens it. `private` is NOT used: the spike proved that an unsigned original of a `private` asset is delivered with HTTP 200. Strict Transformations is not part of the protection and must stay OFF on a cloud whose public images are transformed by the app (see operations-and-rollback.md).

## Flow

```
                      UPLOAD                                              READ
 client ──multipart──▶ API (UploadPropertyImages / AddShortStayListingPhotos)     client ◀── JSON (delivery URLs + srcset)
                        │ validate type, size, header dimensions                       ▲
                        │ UploadListingImageAsync                                      │ IImageDeliveryService.GetUrl / GetSrcSet
                        ▼ (flag ImageDelivery:Enabled)                                 │ (signing happens here, only here)
                Cloudinary: type=authenticated, force_strip,                    DB: stored reference
                eager sync named transformation wm_v1_w480                      .../image/authenticated/v123/<id>.jpg  (unopenable)
                        │ response secure_url is a SIGNED ORIGINAL URL
                        ▼ StripSignature() removes s--SIG--
                DB row: unsigned reference + PublicId

 Delivery URL (what clients get):
 https://res.cloudinary.com/<cloud>/image/authenticated/s--SIG--/t_wm_v1_w800/f_auto,q_auto/v1/<publicId>.jpg
                                                         │            │            └ inside the signed chain (appended later it would be refused)
                                                         │            └ named transformation: resize (c_limit) + logo overlay + strip
                                                         └ signature over the whole path: change anything → 401
```

## Components

| Component | Responsibility |
|---|---|
| `IImageDeliveryService` (Application) | The only way to get a photo URL. Members: `Widths`, `IsManaged`, `GetUrl`, `GetSrcSet`, `GetPublishingUrl`. There is no member that returns, signs or builds a URL of the original; an architecture test enforces that list. |
| `CloudinaryImageDeliveryService` (Infrastructure) | Singleton. Signs with Cloudinary's own algorithm (`Api.UrlImgUp ... Signed(true)`); the C# signatures are checked against Cloudinary's Node SDK output in tests. Fixed widths 480/800/1280/1920. Returns `null`, never the original, when it cannot sign. |
| `CloudinaryMediaStorageService.UploadListingImageAsync` | With the flag on: `authenticated` + synchronous eager `wm_{version}_w480`. If the named transformation does not exist the provider fails the upload, so no photo is stored without a working protected derivative. |
| `ManagedImageUrlJsonConverter` | Output guard on every JSON string. A stored authenticated reference that reaches a DTO by a path nobody mapped (favorites, visits, messages, search requests, home cards, map…) is rewritten to the 800 px delivery URL, or to `null`. |
| `ImageHeaderReader` | JPEG/PNG/WebP dimensions from the header only (no decoding): max 40 MP, max side 12,000, min side 100. |
| `ListingImageBackfill` + `tools/HudhudNestApi.ImageBackfill` | Moves legacy public photos. See `backfill.md`. |
| `ops/watermark/` | `provision.mjs` creates the logo layer and named transformations per version; `smoke.mjs` is the operational smoke test; `make_watermark_logo.py` builds the white logo with dark edge and shadow from the official artwork (originals untouched). |
| Angular `UrlService` | Uses API URLs and srcsets exactly as received. Never builds, edits or signs a Cloudinary URL for an authenticated photo; an unsigned authenticated reference renders the placeholder. |

## Versions

Named transformations are `wm_{version}_w{480|800|1280|1920}`: `c_limit,w_W` → logo layer (`fl_relative`, 48 % of the image width, `g_center`, rotated -28 degrees, 22 % opacity; the owner approved this design on real photographs on 2026-12-17, it replaces the earlier bottom-right design) → `fl_force_strip`, with `allowed_for_strict`. `ImageDelivery:WatermarkVersion` selects the version. A new version is: provision `wm_v2_*` (new logo layer), change the setting. No photo is re-uploaded; derivatives regenerate lazily; v1 URLs already issued keep returning the v1 image (byte-identical, proven in the spike and in test RC-08). Never delete old named transformations or logo layers while any issued URL may still be cached or stored.

## Feature flag

`ImageDelivery:Enabled` (default **false**).

* Off: new photos upload exactly as before (public `upload`). Nothing changes.
* On: new photos are `authenticated`. 
* Independent of the flag: any photo already stored as authenticated is delivered signed (it has no public URL to fall back to), and the JSON guard rewrites any stored reference.
* Legacy public photos pass through unchanged until the backfill migrates them.

## Signed URLs do not expire

A signature has no expiry (Cloudinary tokens were not tested). A signed derivative URL, once issued, works for as long as the asset and the named transformation exist. This is accepted: the derivative is the watermarked picture the site publishes anyway. Consequence: deleting a photo must delete the asset (the delete path does, and invalidates the CDN), and a leaked derivative URL cannot be revoked except by deleting the asset.

## Error handling

| Situation | Behaviour |
|---|---|
| Named transformation missing or version invalid at upload | upload fails (`StorageFailed`), nothing stored; at read time `GetUrl` returns `null` and logs one constant line (no URL, no signature, no secret) |
| Provider unreachable on upload | `StorageFailed` message, uploaded siblings cleaned up |
| Corrupt file / too small / too large / too many pixels | rejected with a validation message before or by the provider; no asset left (test RC-10) |
| Signing impossible for one photo | that photo is omitted from the DTO; never replaced by the original |

## Deletion

* `DeletePropertyImage`: the provider file is deleted **first**; if that fails the row is kept and the owner gets a retryable error (previously the row was dropped first, leaving an unreferenced original). A missing file counts as deleted.
* `DeleteProperty`, `DeleteShortStayListing`, listing expiry: soft delete keeps the rows (with their `PublicId`) and removal from the provider is best effort with a warning log, so an orphan stays traceable to a soft-deleted row. `DeleteImageAsync` tries `authenticated` then `upload`, with `invalidate`.
* `CloudinaryListingImageCompactor` no longer overwrites or recompresses originals (no `Overwrite = true`; an architecture test forbids it in the media code).
