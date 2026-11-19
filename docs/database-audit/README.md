# Database audit (HudhudNest)

Audit-first review of the PostgreSQL schema, run in phases. Nothing in this folder changes code, migrations or any database.

| Phase | Files | Status |
|---|---|---|
| 1. Discovery & audit | `DATABASE_DISCOVERY_AND_AUDIT.md`, `DATABASE_SCHEMA_MAP.md` (generated from pg_catalog), `DATABASE_DUPLICATION_ANALYSIS.md`, `sql/01-production-readonly-discovery.sql` | Done 2026-11-18 (code schema, master cd59509) |
| 2. Integrity & performance | `DATABASE_INTEGRITY_AND_PERFORMANCE.md`, `sql/02-production-readonly-integrity-performance.sql` | Done 2026-11-19 (local 100k-listing measurement; production SQL 02 pending) |
| 3. Security & recovery | `DATABASE_SECURITY_AND_RECOVERY.md`, `DATABASE_MIGRATION_RISKS.md` | Not started |
| 4. Remediation | `DATABASE_REMEDIATION_ROADMAP.md`, `DATABASE_REMEDIATION_CHECKLIST.md`, `DATABASE_FINAL_ASSESSMENT.md` | Not started |

The production script is read-only (READ ONLY transaction ending in ROLLBACK, counts only, no personal data) and was tested on a 79-migration and a 114-migration schema.
