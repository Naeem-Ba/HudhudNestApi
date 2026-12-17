# Image watermarking: implementation baseline

Recorded before any change (2026-12-17). Design: A′ (authenticated originals, named transformations, API-signed URLs), approved after the Phase 0 spike (`watermark-audit/02-spike-results-ar.md` in the project folder).

| Item | API repo | App repo |
|---|---|---|
| Repository | `Naeem-Ba/HudhudNestApi` | `Naeem-Ba/HudhudNest` |
| Base branch | `master` | `main` |
| Work branch | `claude/project-thread-jpcgo9` | `claude/project-thread-jpcgo9` |
| Baseline HEAD | `2d3c6e0e` (ci: remove expired libc6 CVE waiver, #521) | `50eb695` (merge of #401) |
| Working tree | clean | clean |
| Runtime | .NET SDK 10.0.116 | Node 22, Angular `^20.3.34` |
| Cloudinary SDK | `CloudinaryDotNet 1.29.3` | none (no Cloudinary SDK; client only inserts URL transformations) |
| Baseline build | `dotnet build HudhudNestApi.sln`: succeeded, 0 errors | `npm ci` + typecheck clean |

## What the system did before

* Provider is Cloudinary. Originals were uploaded as public `upload` assets and the raw URL was returned in about 82 places.
* The API never decoded an image: it checked a 12-byte signature only.
* The Angular client inserted unsigned `f_auto,q_auto,w_N,c_limit` into `/upload/` URLs (`url.service.ts`).
* `CloudinaryListingImageCompactor` overwrote originals (q40, 1000 px) for Sold/Rented listings.
* `PropertyImage.ThumbnailUrl` was never populated.
* Staging and Production share ONE Cloudinary cloud. Strict Transformations is cloud-wide, so it was never touched here.

## Data-model decision

No new column and no migration. Readiness is "the upload and its synchronous 480 px derivative succeeded"; a failure never stores or exposes the original. The stored reference is the unsigned authenticated URL (`.../image/authenticated/v<version>/<publicId>.jpg`), which opens nowhere on its own; the provider id is derivable from it, and `PublicId` already exists on both photo tables. Migrations are append-only and none was created, so nothing needs to run on any shared database.
