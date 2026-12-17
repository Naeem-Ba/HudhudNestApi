# Image watermarking (design A′)

Status: implemented and tested on an isolated test cloud; not merged, not deployed.

* `final-implementation-report.md`: start here (20 sections, every test with its ID, result and time)
* `implementation-baseline.md`
* `architecture.md`
* `backfill.md`
* `cost-and-performance.md`
* `operations-and-rollback.md`: preparing a cloud, deploy order, smoke test, rollback
* `security-review.md`
* `contact-sheet/`: the watermark on synthetic photos (light, dark, mixed, interior, exterior, small, portrait, square, detail near the corner), and v1 against the heavier candidate

Code: `HudhudNestApi.Application/Common/Images`, `HudhudNestApi.Infrastructure/Media` (+ `Backfill`), `HudhudNestApi/Configuration/ManagedImageUrlJsonConverter.cs`, `tools/HudhudNestApi.ImageBackfill`, `ops/watermark`.
