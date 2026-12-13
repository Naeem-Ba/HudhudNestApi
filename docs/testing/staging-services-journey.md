# Staging services journey (manual)

Workflow: `Staging Services Journey` (Actions, manual). Script: `scripts/staging/services-journey.mjs`. Not part of Production Gate.

## What it checks (HTTP only, synthetic accounts)
Register six accounts through the Staging OTP path, approve a provider through the real admin endpoint, request a service for a property,
accept/schedule/start/complete, exactly one "started" and one "completed" notification linked to the request, rating with criteria,
summary and category filter, report with a reason, admin queue (403 for non-admins, 401 anonymous), admin hides the review with a note,
count recomputed, negative cases (duplicate, wrong party, early/duplicate/self rating, anonymous) and the admin audit row.

## Guards
Refuses unless the database URL contains `STAGING_DATABASE_MARKER` (never `postgres`), the base URL is not the Production host,
and `/api/operational/build-info` says `Staging`. Runs only from the default branch and only after typing `STAGING`.

## Writes to Staging (not undone)
It uses `STAGING_DATABASE_URL` for two steps the public API cannot do: it gives ONE synthetic account the Admin role and it inserts three
synthetic properties. The synthetic users, the provider with two offerings, the requests and the review rows are NOT deleted
(service rows are foreign-key protected from the smoke cleanup endpoint). Everything is tagged `E2E-SVC-<run id>` in the last name or title.
The approved provider stays visible in Staging's service catalog for Damascus.

## Not covered
The browser UI (Android/iOS, the Netlify Staging site), real push delivery, CORS of the Staging web site. See
`e2e/services-journey.spec.ts` in the app repo for the UI journey, which needs an isolated local stack.
