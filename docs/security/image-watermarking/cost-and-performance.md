# Image watermarking: cost and performance

Figures marked **measured** come from runs on the test cloud (Free plan, 25 credits) or from unit tests on the CI-class machine used here. Figures marked **estimate** are arithmetic on those measurements and Cloudinary's published rule that 1 credit ≈ 1,000 transformations (confirmed by the spike: 977 transformations used 0.98 credit). Verify against the real account and plan before relying on them.

## What costs credits

| Event | Transformations |
|---|---|
| New upload (flag on) | 1 (eager 480 px) |
| First request of a size/format that was never requested | 1 per size × format combination, then cached on the CDN |
| Repeat request | 0 (CDN) |
| Backfill of one photo | 1 (eager 480 px) + storage while the public copy still exists |
| New watermark version | up to 1 per size × format per photo, lazily, as photos are requested again |

Sizes: 480, 800, 1280, 1920. Formats: JPEG and WebP through `f_auto` (a browser's Accept header decides; no AVIF in v1).

## Scenarios (estimate)

| Library | Typical use (each photo: 480 + 800 + 1280, 2 formats) | Worst case (all 4 sizes × 2 formats) | Re-version to wm_v2 (worst) |
|---|---|---|---|
| 1,000 photos | 6,000 transformations ≈ 6 credits | 8,000 ≈ 8 credits | ≈ 8 credits |
| 10,000 photos | 60,000 ≈ 60 credits | 80,000 ≈ 80 credits | ≈ 80 credits |

* The Free plan's 25 credits per month cover 1,000 photos with room; **10,000 photos do not fit a Free month even once** (needs a paid plan or spreading the first-request cost, which happens lazily as visitors view photos, not all at once).
* Storage: a backfill keeps the public copy until `--retire-legacy`, so storage of migrated photos is doubled in the interim. Not measured on a real library: needs the real image count and total bytes (SQL count and the Cloudinary usage page).
* Bandwidth is unchanged in kind: derivatives are smaller than the 1.8 MB originals served before.

## Performance

* **Measured:** signing in the API costs about 70 µs per URL (20,000 URLs in 1.4 s, test `PERF_01`). A 40-card page adds about 3 ms; a detail page with 20 photos × (1 + 4 srcset) URLs about 7 ms.
* **Measured:** the API never fetches an image to answer a read; nothing in a request waits on Cloudinary except uploads.
* **Measured:** upload now waits for the synchronous 480 px derivative: 1–2 s per photo on the test cloud (backfill averaged about 2.4 s per photo including the download and four verification requests).
* **Measured:** backfill of 50 photos took 122.9 s at a 120 per minute cap.
* Cloudinary Admin API limit (500 per hour on the test plan) is avoided: the tool verifies through the upload response and delivery requests, not the Admin API.
* Lists carry the main photo only at 800 px with a srcset; page-size photos (1280 px) and their srcsets are sent on detail and management views only, so list payloads stay small.
