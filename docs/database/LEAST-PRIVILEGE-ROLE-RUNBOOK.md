# Least-privilege database role for the API (audit B-02) - runbook, NOT applied

Status: prepared only. Nothing here was run against production or staging. Applying it is the owner's decision.

## Why
The API connects as the `postgres` owner, which also bypasses RLS. An injection or code bug could therefore drop tables,
change schema or read everything. A separate role limited to row reads and writes removes the schema-change part.

## Blocker found while preparing (read first)
`scripts/database/least-privilege-app-role.sql` was tested on 2026-10-29, before RLS was enabled on every table.
RLS is now on for all tables with **zero policies**. A plain role without `BYPASSRLS` therefore sees **no rows**:
the API would start and every query would return empty. Two ways out:

1. Give the role `BYPASSRLS` (`ALTER ROLE hudhudnest_app BYPASSRLS;`). Keeps behavior identical and still blocks DDL/DROP.
   On Supabase, whether the `postgres` role may grant this is **unverified** - try it on a throwaway project first.
2. Write explicit RLS policies for the role (large, 129 tables) - not recommended for this step.

Choose option 1. Remaining benefit: no DROP/ALTER/TRUNCATE-owner actions, no access to other schemas' ownership. Residual risk: still reads all rows.

## Procedure (owner, in a quiet window)
1. Take a fresh backup (GitHub "Database Backup" workflow) and note the run id.
2. On a **local** Postgres with the current schema, run the script with option 1 and start the API with that user; check
   `/health/ready`, a login, a listing read and write, and that `DROP TABLE` is refused.
3. Production: run the script as `postgres` (replace `CHANGE_ME` by a long random password, do not paste it in chat),
   then `ALTER ROLE hudhudnest_app BYPASSRLS;`.
4. On the VPS edit `/opt/hudhudnest/.../api.env`: change user/password in the API's `ConnectionStrings__DefaultConnection` / `DATABASE_URL`
   only (Supabase pooler user format is `hudhudnest_app.<project-ref>`). Keep the Migrator on the owner account.
5. Restart the API; watch `/health/ready` and logs for `permission denied`. Run the smoke test.
6. Hosted jobs (distribution, retention) and Data Protection keys write through the same role; confirm no `permission denied` for 30 minutes.

## Rollback
Put the old connection string back in `api.env` and restart. The role can stay unused or `DROP ROLE hudhudnest_app` later.

## Known risks
- A new migration creating a table via the owner gets rights through `ALTER DEFAULT PRIVILEGES`; verify after the next migration.
- Extension-owned objects (PostGIS `spatial_ref_sys`) may need `GRANT SELECT` explicitly.
