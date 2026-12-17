# Rollout of the engineering standards

Decided 2026-12-17 after the engineering standards audit. The goal is a system that stops new violations, not only a cleaner current codebase. Each gate is a separate pull request.

| Gate | Content (this repository) | Status |
|---|---|---|
| 1. Standards | `ENGINEERING_STANDARDS.md`, `CLAUDE.md`, pull request template, exceptions register | done in this pull request |
| 2. Backend quality | Fixed the known warnings, justified suppressions, then warnings as errors (NuGet advisory warnings excepted), `.editorconfig` with a short selected list of analyzer rules, no regression in tests | done in this pull request |
| 3. Frontend quality | (application repository) | planned |
| 4. Ratchets | Tests that stop the known counts from growing: identity helpers in controllers, direct `UtcNow` in new Application code, file growth, `DbContext` in controllers, tracked bytecode and generated output | planned |
| 5. Gradual | Error contract for new endpoints, notification service responsibilities, domain encapsulation after analysis, ownership checks where the rules match, overall coverage | gradual |

Local checks (a script or a git hook) only help find problems early. Required checks on the pull request are the final enforcement.
