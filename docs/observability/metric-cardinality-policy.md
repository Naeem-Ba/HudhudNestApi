# Metric cardinality policy

Approved dimensions: `operation`, `outcome`, bounded
`failure_reason_category`, `method`, status code/class, `route_group`,
`request_kind`, `span.kind`, `db.system.name`, and environment.

Prohibited dimensions: user/property/request/trace IDs, phone, email, IP, raw
path, query string, exception message, SQL, cache key, city/address, filename,
token IDs, and arbitrary user-controlled text.

New labels require an owner, finite documented values, dashboard/alert use case,
and a test. A dimension with more than 100 expected values per service instance
is rejected unless an explicit capacity review approves it.

## Social distribution (`hudhudnest.social.publication.attempts`)

Owner: social-distribution maintainers. Use case: the two alerts in
`observability/prometheus/rules/hudhudnest-social-alerts.yml`. Test:
`SocialPublicationMetricsTests`.

- `platform`: the `SocialPlatform` enum name (Facebook, Instagram, Telegram,
  TikTok, YouTube, LinkedIn) — 6 values.
- `outcome`: `published`, `retrying`, `failed` (`other` is a defensive fallback).
- `failure_reason_category`: the `SocialPublicationErrorCode` enum name, present
  only when the attempt did not succeed — a fixed enum of fewer than 20 values.

Never labelled with an account, property, publication or external post id.

## Translation quality guardian (`hudhudnest.translation_quality.evaluations`)

Owner: translation maintainers. Use case: log-only measurement of how often an enforcing display policy WOULD replace a
translated/shown field (`TranslationQuality:Enabled`, off by default). Test: `TranslationQualityLogOnlyTests`
(labels are closed sets; no text, listing id or key ever appears).

- `kind`: `property`, `short-stay` (2).
- `field`: `title`, `description`, `street` (3).
- `target`: `ar`, `en`, `de`, `tr` (4).
- `shown`: `translation`, `original` (2).
- `decision`: `clean`, `partial`, `needs_review`, `failed` (4).
- `problem`: `none`, `likely_name`, `uncertain`, `other_script`, `foreign_text` (5).
- `would_fallback`: `true`, `false` (derived from `decision`; kept so one PromQL filter answers the question).

Each dimension is far below 100 values. Reachable series per instance are a few hundred at most, because `decision`,
`problem` and `would_fallback` move together. The counter counts each distinct text once per process (an in-memory memo), so
a restart counts a text again: use it for shares, not for absolute volumes; the persistent per-row record is
`ListingTranslations.QualityStatus`.
