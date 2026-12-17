## Summary

What changes and why. State the root cause in one or two sentences.

## Reuse and scope

- What existing code did you look for and reuse? (name it)
- What is new, and why was reuse not enough?
- Is this one concern? (a feature is not mixed with CI, cleanup or refactoring)

## Validation

- [ ] `dotnet build HudhudNestApi.sln --configuration Release`
- [ ] `dotnet format HudhudNestApi.sln --verify-no-changes --no-restore`
- [ ] Tests added or updated for the behaviour, including the cases that apply to the endpoint (401, 403, 404, validation)
- [ ] CI quality gates reviewed: vulnerability scan, coverage baseline, artifacts

What I did NOT verify:

## Checklist

- [ ] `ENGINEERING_STANDARDS.md` checked; any deviation is listed in `docs/engineering/exceptions.md`
- [ ] No secrets or local configuration files are committed
- [ ] No `bin/`, `obj/`, `.vs/`, bytecode or runtime uploads are committed
- [ ] Authorization is enforced on the server for every new or changed endpoint
- [ ] Database and migration impact reviewed; the API stays compatible with published app versions
- [ ] No quality gate was skipped without documenting why

## Rollback

How to undo this change.
