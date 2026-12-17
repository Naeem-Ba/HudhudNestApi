# Real-photo logo review (test cloud only)

Purpose: let the owner judge the watermark on 5 to 12 of his own real property photos, old logo against the adopted one, without the
photos ever touching Staging, Production, the repositories or the pull requests.

Safety rules the script enforces: separate test cloud only (`SPIKE_CONFIRM_NOT_PROD=yes`, not the Production cloud name, the cloud name
typed again with `--confirm-cloud`); photos and output outside any git repository; 5 to 12 files; every uploaded asset is deleted at the
end, also after a failure (signed URLs never expire, so no asset may stay). Metadata (GPS, camera) is stripped on upload.

```
node review-real-photos.mjs --dir ~/real-photos --out ~/watermark-real-review --confirm-cloud <test cloud name>
python3 compose-review-sheet.py ~/watermark-real-review
```

The sheets (`review-sheet-NN.png`) show, per photo, the old logo and the new logo side by side and the bottom-right corner at 3x. The
owner decides. This tool changes no design and approves nothing. Delete `--out` after the review.

Naming on the test cloud: `wm_v1` is the first, lighter logo; `wm_v3` is the heavier-edge logo adopted as the production "v1" design in
`make_watermark_logo.py`. Production will be provisioned with the adopted design under the name `wm_v1`.
