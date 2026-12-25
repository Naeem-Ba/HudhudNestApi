# Regional administration: decisions

Status values: **Approved** (the owner decided), **Technical** (chosen here, reversible), **Owner Decision** (a safe default is built and waits for confirmation), **Needs Reconciliation**, **Unverified**.

## ADR-1 Scope comes from the database, on every request

Context: tokens live longer than an assignment and Redis can be down. Decision: `AdminScopeResolver` reads role, ban, second factor and assignment for each request, without a cache; the decision transaction reads the assignment again with `FOR SHARE`. Cost: one query a request. Rejected: claims, cache.

## ADR-2 One active administrator is a database rule

Decision: partial unique index on `GovernorateId WHERE Status = 'Active'`, and one on `UserId` for open assignments. The advisory lock only makes the message nicer; `DB-03` runs without it. Replacement happens in one transaction with two saves.

## ADR-3 Restrictions are rows, not a column

Decision: `AdministrativeRestrictions` holds one row for each authority. The older `TakenDownAt` columns stay in step, so every existing public query and the previous API version keep working. Take-downs from before are adopted as `Central`, or as `System` by their fixed texts.

## ADR-4 One engine for central, provincial and older pages

Decision: the older admin commands for listings, providers, reviews and applications call the same engine. Their routes, bodies and answers are unchanged. Report transitions share `ListingReportTransitions`.

## ADR-5 History is append-only in PostgreSQL

Decision: triggers refuse `UPDATE` and `DELETE` on decisions and jurisdiction changes; the free text of a reason can only be blanked. Limit: the owner of the tables can disable a trigger, so this protects from mistakes and from the application, not from whoever controls the server.

## ADR-6 A conflict refuses first and records second

Decision: roll the decision back, then store the referral in its own transaction. If that fails the refusal stands. Rejected: storing the referral inside the decision's transaction, where it would vanish with it.

## ADR-7 Separate surfaces instead of a widened admin API

Decision: `/api/provincial` and `/api/admin/regional`. No existing admin route accepts the new role. No export and no bulk command.

## ADR-8 Two people for access, and a permit for the person

Context: an administrator who can activate an assignment or reset a second factor alone can take over a governorate. Decision: `AdministrativeAccessRequests` is the only way to a first activation and to a new second factor. Two central administrators approve with their own accounts; the second receives a one-time code (12 signs, 60 random bits, 30 minutes, five wrong attempts) bound to one request, one account, one assignment. Only its hash is stored. Whatever factor and session existed before is dropped at the approval. Limits:

- Granting the role `Admin` still takes one central administrator. Someone who does this for a second account of their own could give both approvals. Neither approver may therefore have received the role within the last seven days, and every other administrator is told by e-mail when it is given. That makes the misuse slow and visible, not impossible. `AdminRoleSecondApprovalRequired` closes it, and is built but off by decision of the owner (2026-12-25). When on, the first call for the role `Admin` is recorded in the audit log and answered with 409 `ADMIN_ROLE_AWAITS_SECOND_APPROVAL`, which published clients show as "not done"; the same call by another established administrator within three days grants the role. There is no refuse button: a request that nobody confirms runs out. A disabled account that still has the role is enabled again by one administrator, as before.
- A central administrator who loses their own factor and recovery codes has no path here.
- A person without a confirmed e-mail address gets no automatic notice; the page tells the approvers.

## ADR-9 The database hides the listings of a suspended office

Decision: the suspension writes the restrictions, and a trigger refuses every later publication. The rule sits in PostgreSQL because listings are published from several places, the previous API version included. The trigger takes a share lock on the office, so a publication and a suspension at the same moment cannot pass each other. It fires only when a listing newly appears under the office: an ordinary edit of a published one takes no office lock and cannot deadlock with a suspension.

## Register

| Decision | Status | Treatment |
|---|---|---|
| D-1 role `ProvinceAdmin`, `Admin` central | Approved | built |
| D-2 moderation after publication, by risk | Approved | built, `RiskCasesEnabled` off |
| D-3 office works before approval, not in the directory; suspension independent of the owner | Approved | built, `OfficeApprovalRequired` off |
| D-4 one active primary, history, atomic transfer, no deputies | Approved | built |
| D-5 `HeadquartersGovernorateId`, service area grants nothing | Approved | built; mandatory by switch because older apps do not send it |
| D-6 no governorate: central queue | Approved | built |
| D-7 second factor before activation, step-up, revocation | Approved | built, with recovery (ADR-8) |
| D-8 no decision with a conflict, refer to central | Approved | built |
| D-9 administrative records are not deleted automatically | Approved | built |
| First activation and recovery of a second factor | Approved 2026-12-24 (condition: the written procedure) | built: ADR-8, [access-runbook.md](access-runbook.md) |
| Office owner as administrator of their own governorate | Approved 2026-12-24: forbidden in the first trial | built; to be looked at again with figures from the trial |
| A rejected office may publish or link new listings | Approved 2026-12-24: no | built |
| Listings of a suspended office | Approved 2026-12-24: hidden, never published again by themselves | built: ADR-9 |
| Province administrator sees the owner's phone | Approved 2026-12-24: no | built |
| How often the second factor is asked again | Approved 2026-12-24 | at each new access token; ten minutes for sensitive commands |
| A central administrator deciding on their own item | Approved 2026-12-24: forbidden, another central administrator decides | built, older admin pages included |
| Retention | Approved 2026-12-24: not without limit; legal review before Production | proposal in [retention.md](retention.md), nothing is deleted yet |
| Granting `Admin` with a single approval | Approved 2026-12-25: two approvals, switched off for now | built, `AdminRoleSecondApprovalRequired` off; until then seven days before such a person counts as an approver, see ADR-8 |
| Reactivating a suspended assignment takes one central administrator | Owner Decision | unchanged; a recovery of the second factor cannot be skipped this way |
| A one-time code of the authenticator app can be used twice within its minute or two | Needs Reconciliation | older behaviour of the central second factor; a change of its own |
| A rejected office may bring back its own expired listings | Owner Decision | allowed: such a listing is not new |
| Comparing shared phone numbers or email addresses | Owner Decision | not built |
| Governorate can be taken out of a listing by its owner | Needs Reconciliation | design: never; built: possible while nothing administrative is open, recorded, and the item goes to the central queue. Refusing it would break older apps that clear a location |
| Weights and deadlines of the risk score | Unverified | constants from the design; run them on Staging first |
| Declared governorate matches the real place | Unverified | not compared with coordinates |
| Isolation of Staging, production value of `Security:AdminMfa:Mode`, database role of the API | Unverified | to be checked by the owner before the pilot |
| Deadlines of 24, 48 and 120 hours, with no deputy | Technical | overdue cases appear in the central queue |
| `HideCategory` from the design | Technical | replaced by reason codes |
| Reports are not assigned to a province administrator | Technical | the governorate is the assignment |
