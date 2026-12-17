# Instructions for agents and contributors

Read `ENGINEERING_STANDARDS.md` before you start and check it before you open a pull request. This file does not repeat the rules, so the two cannot drift apart. Known accepted deviations are in `docs/engineering/exceptions.md`; the rollout of the automated gates is in `docs/engineering/rollout.md`.

## Checks to run locally

```
dotnet build HudhudNestApi.sln --configuration Release   # warnings fail the build
dotnet format HudhudNestApi.sln --verify-no-changes --no-restore
dotnet test tests/HudhudNestApi.Architecture.Tests --configuration Release
```

The integration, auth and infrastructure test projects need PostgreSQL/PostGIS and Redis; the CI workflow shows how they are started. Say in the pull request which checks you ran and which you could not.

A local run is not approval to merge or deploy. The required checks on the pull request decide.

## Project facts that are easy to get wrong

- Default branch is `master`. Nothing deploys automatically; production deploys use the `VPS Release` workflow.
- Schema changes go through the separate Migrator project, by hand, before the API is deployed.
- Do not add "Co-Authored-By", session links or "Generated with" lines to commits, pull request bodies or comments in this repository.
- Pull request template: `.github/pull_request_template.md`.
